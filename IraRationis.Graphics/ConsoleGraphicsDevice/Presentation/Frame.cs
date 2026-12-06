// /*
//  * @file Frame.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Presentation\Frame.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Diagnostics.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    // Guest frame event ABI and host clock policy. Event kinds above the
    // last supported kind retain the existing clamping behavior.
    private const uint FrameOriginEventKind = 0;

    private const uint FrameLastEventKind = 2;

    private const int FrameEventKindCount = 3;

    private const uint FrameTokenOnTimeoutFlag = 2;

    private const int FrameWaitSucceeded = 0;

    private const int FrameWaitTimedOut = 1;

    private const uint DefaultFrameIntervalMicroseconds = 16_667;

    private const double FrameMicrosecondsPerSecond = 1_000_000.0;

    private const double FrameMillisecondsPerSecond = 1000.0;

    private const int FrameInitialWaitObservations = 4;

    private const int FrameSleepThresholdMilliseconds = 2;

    private const int FrameSpinTailMilliseconds = 1;

    private const int FrameSpinIterations = 32;

    private const int SetFrameIntervalSlot = 78;

    private const int ScheduleFrameEventSlot = 79;

    private const int WaitFrameEventSlot = 80;

    private const int FrameStatisticsSlot = 81;

    private static readonly Lock FrameGate = new();

    private static readonly Lock[] FrameEventGates = [new(), new(), new()];

    private static readonly long[] LastFrameTicks = new long[FrameEventKindCount];

    private static long _frameStart = Stopwatch.GetTimestamp();

    private static long _frameInterval = IntervalTicks(microseconds: DefaultFrameIntervalMicroseconds);

    private static long _firstFrameTick;

    private static long _frameToken;

    private static int _reportedEventOffsets;

    private static int _frameWaits;

    private static long IntervalTicks(
        uint microseconds)
    {
        return Math.Max(
            val1: 1L,
            val2: (long)Math.Round(a: microseconds * (Stopwatch.Frequency / FrameMicrosecondsPerSecond)));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int SetFrameInterval(
        nint self,
        nint output,
        uint length,
        uint period,
        uint flags)
    {
        var interval = length == 0
            ? DefaultFrameIntervalMicroseconds
            : length;

        lock (FrameGate)
        {
            _firstFrameTick = Math.Max(
                val1: LastFrameTicks[0],
                val2: Math.Max(
                    val1: LastFrameTicks[1],
                    val2: LastFrameTicks[2]));

            _frameStart = Stopwatch.GetTimestamp();

            _frameInterval = IntervalTicks(microseconds: interval);
        }

        Console.Error.WriteLine(
            value:
            $"[graphics] Frame interval {interval} us ({FrameMicrosecondsPerSecond / interval:F2} Hz), period={period}, flags=0x{flags:X}.");

        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int ScheduleFrameEvent(
        nint self,
        uint kind,
        uint offset,
        nint list,
        uint flags)
    {
        using var timing = BeginTiming(stage: GraphicsStage.FrameSchedule);

        // Like upstream, all event kinds are scheduled at the tick; offsets are not yet modeled.
        if ((offset != 0 || list != 0 || flags != 0)
            && Interlocked.Exchange(
                location1: ref _reportedEventOffsets,
                value: 1)
            == 0)
        {
            Console.Error.WriteLine(
                value:
                $"[graphics] Frame event kind={kind}, offset={offset}, flags=0x{flags:X}; using clock-only scheduling.");
        }

        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int WaitFrameEvent(
        nint self,
        uint kind,
        uint timeoutMs,
        nint list,
        uint flags,
        ulong* token)
    {
        using var timing = BeginTiming(stage: GraphicsStage.FrameEvent);

        var index = (int)Math.Min(
            val1: kind,
            val2: FrameLastEventKind);

        var timeout = timeoutMs * (Stopwatch.Frequency / FrameMillisecondsPerSecond);
        var lockStarted = Stopwatch.GetTimestamp();

        lock (FrameEventGates[index])
        {
            if (EnableTiming)
            {
                RecordTiming(
                    stage: GraphicsStage.FrameEventLock,
                    ticks: Stopwatch.GetTimestamp() - lockStarted);
            }

            long tick;
            long delay;

            lock (FrameGate)
            {
                var elapsed = Math.Max(
                    val1: 0,
                    val2: Stopwatch.GetTimestamp() - _frameStart);

                var next = _firstFrameTick + elapsed / _frameInterval + 1;

                tick = Math.Max(
                    val1: next,
                    val2: LastFrameTicks[index] + 1);

                delay = Math.Max(
                    val1: 0,
                    val2: (tick - _firstFrameTick) * _frameInterval - elapsed);

                if (timeout >= delay && tick > LastFrameTicks[index] + 1)
                {
                    // A late blocking wait can consume the tick which already passed.
                    tick--;

                    delay = 0;
                }
            }

            var timedOut = delay > timeout;

            var sleepTicks = timedOut
                ? (long)timeout
                : delay;

            var started = Stopwatch.GetTimestamp();

            using (BeginTiming(stage: GraphicsStage.FrameSleep))
            {
                SleepFrameTicks(ticks: sleepTicks);
            }

            if (!timedOut)
            {
                lock (FrameGate)
                {
                    LastFrameTicks[index] = Math.Max(
                        val1: LastFrameTicks[index],
                        val2: tick);
                }
            }

            if (kind == FrameOriginEventKind && (!timedOut || (flags & FrameTokenOnTimeoutFlag) != 0))
            {
                var frame = (ulong)Interlocked.Increment(location: ref _frameToken);

                if (token != null)
                {
                    *token = frame;
                }
            }

            if (!EnableTiming)
            {
                return timedOut
                    ? FrameWaitTimedOut
                    : FrameWaitSucceeded;
            }

            var observation = Interlocked.Increment(location: ref _frameWaits);

            if (observation > FrameInitialWaitObservations && (observation & (observation - 1)) != 0)
            {
                return timedOut
                    ? FrameWaitTimedOut
                    : FrameWaitSucceeded;
            }

            var actualMs = Stopwatch.GetElapsedTime(startingTimestamp: started)
                .TotalMilliseconds;

            var requestedMs = sleepTicks * FrameMillisecondsPerSecond / Stopwatch.Frequency;

            LogPerformance(
                message: FormattableString.Invariant(
                    formattable:
                    $"[performance] IRX-R26-FRAME: observation={observation}; kind={kind}; timeoutMs={timeoutMs}; flags=0x{flags:X}; requestedSleepMs={requestedMs:F3}; elapsedMs={actualMs:F3}; timedOut={timedOut}."));

            return timedOut
                ? FrameWaitTimedOut
                : FrameWaitSucceeded;
        }
    }

    private static void SleepFrameTicks(
        long ticks)
    {
        if (ticks <= 0)
        {
            return;
        }

        var deadline = Stopwatch.GetTimestamp() + ticks;

        for (;;)
        {
            var remaining = deadline - Stopwatch.GetTimestamp();

            if (remaining <= 0)
            {
                return;
            }

            var milliseconds = remaining * (FrameMillisecondsPerSecond / Stopwatch.Frequency);

            if (milliseconds >= FrameSleepThresholdMilliseconds)
            {
                Thread.Sleep(
                    millisecondsTimeout: (int)Math.Min(
                        val1: int.MaxValue,
                        val2: Math.Floor(d: milliseconds - FrameSpinTailMilliseconds)));
            }
            else
            {
                // Only the final short interval is spun; no CPU-wide busy wait.
                Thread.SpinWait(iterations: FrameSpinIterations);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int FrameStatistics(
        nint self,
        ulong token,
        uint kinds,
        uint* count,
        nint output)
    {
        using var timing = BeginTiming(stage: GraphicsStage.FrameStats);

        // Upstream exposes no statistics yet; do not manufacture present timestamps.
        if (count != null)
        {
            *count = 0;
        }

        return 0;
    }

    private static void RegisterFrameMethods(
        nint* table)
    {
        table[SetFrameIntervalSlot]
            = (nint)(delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, int>)&SetFrameInterval;

        table[ScheduleFrameEventSlot]
            = (nint)(delegate* unmanaged[Stdcall]<nint, uint, uint, nint, uint, int>)&ScheduleFrameEvent;

        table[WaitFrameEventSlot]
            = (nint)(delegate* unmanaged[Stdcall]<nint, uint, uint, nint, uint, ulong*, int>)&WaitFrameEvent;

        table[FrameStatisticsSlot]
            = (nint)(delegate* unmanaged[Stdcall]<nint, ulong, uint, uint*, nint, int>)&FrameStatistics;
    }
}
