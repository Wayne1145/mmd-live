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
    public Motion Latest
    {
        get
        {
            var sample = frames.Latest;
            return sample.Expired(Stopwatch.GetTimestamp()) ? Motion.Empty : sample.Detected;
        }
    }

    public InputSample Read(out Bitmap? preview)
    {
        var sample = frames.Read(out preview);
        if (stop?.IsCancellationRequested != true && !sample.Expired(Stopwatch.GetTimestamp()))
            return sample;
        preview?.Dispose();
        preview = null;
        return InputSample.Empty;
    }

    string status = "等待输入";
    public string Status => Volatile.Read(ref status);

    public MotionInput(int adapter) => this.adapter = adapter;

    public async Task Start(Source source)
    {
        await Stop();
        var cancellation = new CancellationTokenSource();
        stop = cancellation;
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
            status = ex.GetBaseException().Message;
            frames.Publish(InputSample.Empty, null);
        }
    }

    void Produce(Source source, ChannelWriter<StampedFrame> writer, CancellationToken token)
    {
        try
        {
            using var cap = new VideoCapture();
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
                        throw new IOException("摄像头连接中断，可重新选择输入设备");
                    if (frameNo == 0)
                        throw new IOException("视频缺少可读取的帧");
                    cap.PosFrames = 0;
                    frameNo = 0;
                    clock.Restart();
                    continue;
                }
                status =
                    $"{(camera ? "摄像头" : "视频")}   {frame.Width} × {frame.Height}   {fps:0.#} fps";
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
            writer.TryComplete();
        }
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
