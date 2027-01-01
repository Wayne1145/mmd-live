using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using MmdLive.Rendering;
using MmdLive.Rig;
using MmdLive.Tracking;

namespace MmdLive;

// The avatar together with the input frame that it follows.
internal sealed record AvatarPose(InputSample Sample, RigSnapshot Bones, Matrix4x4 View, bool FullBody);

// Moves and draws the avatar on its own thread, so nothing the console does can hold OBS up:
// dragging the window, opening a menu, drawing the preview. Both threads use the renderer and its
// graphics device, each only while it holds Gate.
internal sealed class AvatarLoop : IDisposable
{
    public const int FrameRate = 120;
    public readonly object Gate = new();
    readonly object turn = new();
    readonly Thread thread;
    volatile bool stopping;
    volatile AvatarPose? pose;
    int frames;
    long traced;

    Renderer? Renderer;
    MotionInput? Input;
    GlassSurface? Mirror;

    // What to draw with, or nulls before any of it is disposed.
    public void Use(Renderer? renderer, MotionInput? input, GlassSurface? mirror)
    {
        lock (turn)
            (Renderer, Input, Mirror) = (renderer, input, mirror);
    }

    public volatile bool TraceBones;

    public AvatarPose? Pose => pose;

    // Called once for every drawn frame.
    public Action<Motion, long>? Drawn;

    public AvatarLoop()
    {
        thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "Avatar",
            Priority = ThreadPriority.AboveNormal,
        };
        thread.Start();
    }

    public int TakeFrames() => Interlocked.Exchange(ref frames, 0);

    void Run()
    {
        using var pace = new Pace(FrameRate);
        while (!stopping)
        {
            pace.Wait();
            lock (turn)
            {
                Renderer?.WaitForTurn();
                lock (Gate)
                    Frame();
            }
        }
    }

    void Frame()
    {
        if (Renderer is not { Rig: { } rig } renderer || Input is not { } input)
            return;
        var sample = input.Sample;
        long now = Stopwatch.GetTimestamp();
        var driven = rig.ApplySample(sample, renderer.FullBody, now);
        rig.StepPhysics(now);
        renderer.Render();
        if (sample.Stamp == 0)
            pose = null;
        // A still image keeps its sample while the avatar settles into the pose.
        else if (
            TraceBones
            && driven != null
            && (!ReferenceEquals(pose?.Sample, sample) || Stopwatch.GetElapsedTime(traced, now).TotalMilliseconds > 200)
        )
        {
            traced = now;
            // The card beside the skeleton shows the avatar at this same moment.
            Mirror?.TakeAvatar();
            pose = new(sample, rig.Snapshot(driven, sample.Detected), renderer.ViewProjection, renderer.FullBody);
        }
        Interlocked.Increment(ref frames);
        Drawn?.Invoke(sample.Detected, sample.Stamp);
    }

    // Draws the bones again although the input has not changed, after a change of the picture.
    public void Retrace() => pose = null;

    public void Dispose()
    {
        stopping = true;
        thread.Join();
    }
}

// Keeps a loop at an even rate.
internal sealed class Pace(int rate) : IDisposable
{
    // An ordinary wait is only accurate to a millisecond or more, too coarse for frames this short.
    readonly nint timer = CreateWaitableTimerEx(0, 0, 2, 0x1F0003);
    readonly long period = Stopwatch.Frequency / rate;
    long next;

    public void Wait()
    {
        long now;
        while ((now = Stopwatch.GetTimestamp()) < next)
        {
            long due = -Math.Max(1, (next - now) * 10_000_000 / Stopwatch.Frequency);
            if (timer == 0 || !SetWaitableTimer(timer, ref due, 0, 0, 0, false))
                Thread.Sleep(1);
            else
                _ = WaitForSingleObject(timer, 100);
        }
        // After a hold-up it catches up by two frames at most.
        next = Math.Max(next, now - 2 * period) + period;
    }

    public void Dispose()
    {
        if (timer != 0)
            CloseHandle(timer);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW")]
    static extern nint CreateWaitableTimerEx(nint security, nint name, uint flags, uint access);

    [DllImport("kernel32.dll")]
    static extern bool SetWaitableTimer(nint timer, ref long due, int period, nint done, nint state, bool resume);

    [DllImport("kernel32.dll")]
    static extern uint WaitForSingleObject(nint handle, uint ms);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(nint handle);
}
