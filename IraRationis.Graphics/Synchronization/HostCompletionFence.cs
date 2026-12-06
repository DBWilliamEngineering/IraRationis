// /*
//  * @file HostCompletionFence.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Synchronization\HostCompletionFence.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Diagnostics;
using GraphicsDevice = IraRationis.Graphics.ConsoleGraphicsDevice.ConsoleGraphicsDevice;

namespace IraRationis.Graphics.Synchronization;

// Exclusive leases: a timeline is returned only after every signal has completed.
// Never pool a guest fence or share an outstanding signal between queues.
internal sealed unsafe class HostCompletionFence : IDisposable
{
    private const int MaximumIdle = 16;

    private static readonly Lock PoolGate = new();

    private static readonly Stack<HostCompletionFenceFenceTimeline> Idle = new();

    private HostCompletionFenceFenceTimeline? _timeline;

    private bool _waiting;

    public HostCompletionFence()
    {
        var device = (nint)GraphicsDevice._host;

        lock (PoolGate)
        {
            while (Idle.TryPop(result: out var timeline))
            {
                if (timeline.Device == device && timeline.Value < ulong.MaxValue - 1)
                {
                    _timeline = timeline;

                    Interlocked.Increment(location: ref GraphicsDevice.FenceReuses);

                    return;
                }

                timeline.Dispose();
            }
        }

        _timeline = new HostCompletionFenceFenceTimeline(device: device);

        Interlocked.Increment(location: ref GraphicsDevice.FenceCreations);
    }

    public void Dispose()
    {
        var timeline = Interlocked.Exchange(
            location1: ref _timeline,
            value: null);

        if (timeline == null)
        {
            return;
        }

        if (_waiting)
        {
            Environment.FailFast(message: "[graphics] R24 attempted to return an in-flight completion fence.");
        }

        lock (PoolGate)
        {
            if (Idle.Count < MaximumIdle && timeline.Device == (nint)GraphicsDevice._host)
            {
                Idle.Push(item: timeline);

                return;
            }
        }

        timeline.Dispose();
    }

    public void Wait(
        nint queue)
    {
        var timeline = _timeline
            ?? throw new ObjectDisposedException(objectName: nameof(HostCompletionFence));

        if (_waiting || timeline.Value >= ulong.MaxValue - 1)
        {
            Environment.FailFast(message: "[graphics] R24 invalid completion fence lease or exhausted timeline.");
        }

        _waiting = true;

        var started = Stopwatch.GetTimestamp();
        var value = ++timeline.Value;

        var resultCode =
            ((delegate* unmanaged[Stdcall]<nint, nint, ulong, int>)GraphicsDevice.Slot(
                value: queue,
                index: 14))(
                queue,
                timeline.Fence,
                value);

        if (resultCode < 0)
        {
            Environment.FailFast(message: $"[graphics] Completion fence signal failed: 0x{resultCode:X8}.");
        }

        var getCompleted =
            (delegate* unmanaged[Stdcall]<nint, ulong>)GraphicsDevice.Slot(
                value: timeline.Fence,
                index: 8);

        var completed = getCompleted(timeline.Fence);

        if (completed == ulong.MaxValue)
        {
            Environment.FailFast(message: "[graphics] GPU removed while waiting for command memory writes.");
        }

        if (completed < value)
        {
            // The previous wait consumed the auto-reset event's only signal before releasing the lease.
            var setEvent =
                (delegate* unmanaged[Stdcall]<nint, ulong, nint, int>)GraphicsDevice.Slot(
                    value: timeline.Fence,
                    index: 9);

            resultCode = setEvent(
                timeline.Fence,
                value,
                timeline.Completion.SafeWaitHandle.DangerousGetHandle());

            if (resultCode < 0)
            {
                Environment.FailFast(
                    message: $"[graphics] Completion fence event registration failed: 0x{resultCode:X8}.");
            }

            if (!timeline.Completion.WaitOne(millisecondsTimeout: GraphicsDevice.MemoryWaitTimeoutMilliseconds))
            {
                Environment.FailFast(
                    message: "[graphics] GPU completion timed out before deferred memory publication.");
            }

            completed = getCompleted(timeline.Fence);

            if (completed == ulong.MaxValue || completed < value)
            {
                Environment.FailFast(
                    message: $"[graphics] Invalid GPU completion: expected={value}, actual={completed}.");
            }
        }

        _waiting = false;

        GraphicsDevice.RecordFenceWait(ticks: Stopwatch.GetTimestamp() - started);
    }
}
