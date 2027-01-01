using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using MmdLive.Tracking;
using OpenCvSharp;

namespace MmdLive;

internal sealed record StampedFrame(Mat Image, long Stamp);

internal sealed record PreviewArea(System.Drawing.Size Size);

internal enum SourceKind
{
    Image,
    Video,
    Camera,
}

// Path holds the file, or the device name for a camera.
internal sealed record Source(SourceKind Kind, string Path, int CameraIndex = 0);

internal sealed class MotionInput : IDisposable
{
    readonly int adapter;
    // Loading seven DirectML sessions takes seconds. Keep them across input switches; only the
    // worker task touches the tracker, and Stop awaits that task before another starts.
    Tracking.Tracker? tracker;
    CancellationTokenSource? stop;
    Task work = Task.CompletedTask;
    readonly PreviewMailbox frames = new();
    // Where the preview draws the input, or null while it is hidden and no image is needed.
    public volatile PreviewArea? PreviewArea;
    public Motion Latest => Sample.Detected;

    public InputSample Sample => Current(frames.Latest);

    InputSample Current(InputSample sample) =>
        stop?.IsCancellationRequested != true && !sample.Expired(Stopwatch.GetTimestamp())
            ? sample
            : InputSample.Empty;

    public InputSample Read(out Bitmap? preview)
    {
        var sample = Current(frames.Read(out preview));
        if (sample.Stamp != 0)
            return sample;
        preview?.Dispose();
        preview = null;
        return InputSample.Empty;
    }

    string status = "等待输入";
    long captured;
    string? failure;

    // Why the last source ended by itself, or null while it runs or after a normal stop.
    public string? Failure => Volatile.Read(ref failure);
    public string Status => Volatile.Read(ref status);

    // Frames read from the camera or video so far. A still image does not count.
    public long Captured => Volatile.Read(ref captured);

    public MotionInput(int adapter) => this.adapter = adapter;

    public async Task Start(Source source)
    {
        await Stop();
        var cancellation = new CancellationTokenSource();
        stop = cancellation;
        failure = null;
        status = "正在准备 GPU 追踪…";
        work = Task.Run(() => Run(source, cancellation.Token));
    }

    async Task Run(Source source, CancellationToken token)
    {
        try
        {
            var tracker = this.tracker ??= new Tracking.Tracker(Program.Models, adapter);
            tracker.Reset();
            if (token.IsCancellationRequested)
                return;
            if (source.Kind == SourceKind.Image)
            {
                using var image = Cv2.ImDecode(File.ReadAllBytes(source.Path), ImreadModes.Color);
                if (image.Empty())
                    throw new InvalidDataException("图片解码失败");
                long stamp = Stopwatch.GetTimestamp();
                var detected = tracker.Track(image);
                token.ThrowIfCancellationRequested();
                frames.Publish(
                    new(detected, stamp, Still: true),
                    PreviewMailbox.FitTo(image, PreviewArea?.Size ?? new(image.Width, image.Height))
                );
                status = $"图片   {image.Width} × {image.Height}";
                return;
            }
            var channel = Channel.CreateBounded<StampedFrame>(
                new BoundedChannelOptions(1)
                {
                    SingleReader = true,
                    SingleWriter = true,
                    FullMode = BoundedChannelFullMode.DropOldest,
                },
                d => d.Image.Dispose()
            );
            using var captureStop = CancellationTokenSource.CreateLinkedTokenSource(token);
            var producer = Task.Run(
                () => Produce(source, channel.Writer, captureStop.Token),
                CancellationToken.None
            );
            try
            {
                await foreach (var frame in channel.Reader.ReadAllAsync(token))
                {
                    using (frame.Image)
                    {
                        // Scale the preview beside the tracker so the pose does not wait for it.
                        Task<Bitmap>? image = PreviewArea is { } area
                            ? Task.Run(() => PreviewMailbox.FitTo(frame.Image, area.Size))
                            : null;
                        Motion detected;
                        try
                        {
                            detected = tracker.Track(frame.Image);
                        }
                        finally
                        {
                            // The task reads frame.Image, which is disposed below.
                            if (image != null)
                                await image;
                        }
                        frames.Publish(new(detected, frame.Stamp), image?.Result);
                        token.ThrowIfCancellationRequested();
                    }
                }
            }
            finally
            {
                captureStop.Cancel();
                await producer;
                while (channel.Reader.TryRead(out var remaining))
                    remaining.Image.Dispose();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            frames.Publish(InputSample.Empty, null);
            Volatile.Write(ref failure, ex.GetBaseException().Message);
        }
    }

    void Produce(Source source, ChannelWriter<StampedFrame> writer, CancellationToken token)
    {
        var cap = new VideoCapture();
        try
        {
            bool camera = source.Kind == SourceKind.Camera;
            if (camera)
                CameraDevices.Open(cap, source.CameraIndex);
            else if (!cap.Open(source.Path, VideoCaptureAPIs.FFMPEG))
                throw new IOException("视频解码失败");
            double fps = cap.Fps is > 1 and < 240 ? cap.Fps : 30;
            long frameNo = 0;
            var clock = Stopwatch.StartNew();
            while (!token.IsCancellationRequested)
            {
                var frame = new Mat();
                if (!cap.Read(frame) || frame.Empty())
                {
                    frame.Dispose();
                    if (camera)
                    {
                        if (frameNo == 0)
                            throw new IOException("摄像头没有送出画面，可能正被其他程序占用。");
                        cap.Dispose();
                        cap = new VideoCapture();
                        if (!Reconnect(cap, source, token))
                            return;
                        continue;
                    }
                    if (frameNo == 0)
                        throw new IOException("视频缺少可读取的帧");
                    cap.PosFrames = 0;
                    frameNo = 0;
                    clock.Restart();
                    continue;
                }
                status = $"{(camera ? "摄像头" : "视频")}   {frame.Width} × {frame.Height}";
                Interlocked.Increment(ref captured);
                if (!writer.TryWrite(new StampedFrame(frame, Stopwatch.GetTimestamp())))
                    frame.Dispose();
                frameNo++;
                if (!camera)
                {
                    var delay = frameNo * 1000 / fps - clock.Elapsed.TotalMilliseconds;
                    if (delay > 1)
                        token.WaitHandle.WaitOne((int)Math.Min(1000, delay));
                }
            }
        }
        finally
        {
            cap.Dispose();
            writer.TryComplete();
        }
    }

    // A loose cable must not end a stream. Waits for the same device, which may return at
    // another index, until it opens or the performer stops the input.
    bool Reconnect(VideoCapture cap, Source source, CancellationToken token)
    {
        status = "摄像头断开，正在重新连接…";
        while (!token.WaitHandle.WaitOne(1000))
        {
            try
            {
                int index = Array.IndexOf(CameraDevices.Names(), source.Path);
                if (index < 0)
                    continue;
                CameraDevices.Open(cap, index);
                return true;
            }
            // Not ready yet, or taken by another program meanwhile. Try again.
            catch (Exception) { }
        }
        return false;
    }

    public async Task Stop()
    {
        if (stop != null)
        {
            stop.Cancel();
            await work;
            stop.Dispose();
            stop = null;
        }
        failure = null;
        frames.Publish(InputSample.Empty, null);
        status = "等待输入";
    }

    public void Dispose()
    {
        stop?.Cancel();
        try
        {
            work.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException) { }
        // A worker that ignores cancellation still owns the tracker. Leave it to process exit.
        if (work.IsCompleted)
            tracker?.Dispose();
        frames.Dispose();
    }
}
