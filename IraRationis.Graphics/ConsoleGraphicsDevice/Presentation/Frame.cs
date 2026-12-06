// SPDX-License-Identifier: GPL-3.0-or-later
// Frame clock semantics derived from Zettrox/ztrx victory-gpu/src/frame.rs.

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
    private static long _frameInterval = IntervalTicks(DefaultFrameIntervalMicroseconds);
    private static long _firstFrameTick;
    private static long _frameToken;
    private static int _reportedEventOffsets;
    private static int _frameWaits;

    private static long IntervalTicks(uint microseconds)
    {
        return Math.Max(1L, (long)Math.Round(microseconds * (Stopwatch.Frequency / FrameMicrosecondsPerSecond)));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int SetFrameInterval(nint self, nint output, uint length, uint period, uint flags)
    {
        var interval = length == 0 ? DefaultFrameIntervalMicroseconds : length;

        lock (FrameGate)
        {
            _firstFrameTick = Math.Max(LastFrameTicks[0], Math.Max(LastFrameTicks[1], LastFrameTicks[2]));

            _frameStart = Stopwatch.GetTimestamp();

            _frameInterval = IntervalTicks(interval);
        }

        Console.Error.WriteLine(
            $"[graphics] Frame interval {interval} us ({FrameMicrosecondsPerSecond / interval:F2} Hz), period={period}, flags=0x{flags:X}.");

        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int ScheduleFrameEvent(nint self, uint kind, uint offset, nint list, uint flags)
    {
        using var timing = BeginTiming(GraphicsStage.FrameSchedule);

        // Like upstream, all event kinds are scheduled at the tick; offsets are not yet modeled.
        if ((offset != 0 || list != 0 || flags != 0) && Interlocked.Exchange(ref _reportedEventOffsets, 1) == 0)
        {
            Console.Error.WriteLine(
                $"[graphics] Frame event kind={kind}, offset={offset}, flags=0x{flags:X}; using clock-only scheduling.");
        }

        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int WaitFrameEvent(nint self, uint kind, uint timeoutMs, nint list, uint flags, ulong* token)
    {
        using var timing = BeginTiming(GraphicsStage.FrameEvent);

        var index = (int)Math.Min(kind, FrameLastEventKind);
        var timeout = timeoutMs * (Stopwatch.Frequency / FrameMillisecondsPerSecond);
        var lockStarted = Stopwatch.GetTimestamp();

        lock (FrameEventGates[index])
        {
            if (EnableTiming)
            {
                RecordTiming(GraphicsStage.FrameEventLock, Stopwatch.GetTimestamp() - lockStarted);
            }

            long tick;
            long delay;

            lock (FrameGate)
            {
                var elapsed = Math.Max(0, Stopwatch.GetTimestamp() - _frameStart);
                var next = _firstFrameTick + elapsed / _frameInterval + 1;

                tick = Math.Max(next, LastFrameTicks[index] + 1);

                delay = Math.Max(0, (tick - _firstFrameTick) * _frameInterval - elapsed);

                if (timeout >= delay && tick > LastFrameTicks[index] + 1)
                {
                    // A late blocking wait can consume the tick which already passed.
                    tick--;

                    delay = 0;
                }
            }

            var timedOut = delay > timeout;
            var sleepTicks = timedOut ? (long)timeout : delay;
            var started = Stopwatch.GetTimestamp();

            using (BeginTiming(GraphicsStage.FrameSleep))
            {
                SleepFrameTicks(sleepTicks);
            }

            if (!timedOut)
            {
                lock (FrameGate)
                {
                    LastFrameTicks[index] = Math.Max(LastFrameTicks[index], tick);
                }
            }

            if (kind == FrameOriginEventKind && (!timedOut || (flags & FrameTokenOnTimeoutFlag) != 0))
            {
                var frame = (ulong)Interlocked.Increment(ref _frameToken);

                if (token != null)
                {
                    *token = frame;
                }
            }

            if (!EnableTiming)
            {
                return timedOut ? FrameWaitTimedOut : FrameWaitSucceeded;
            }

            var observation = Interlocked.Increment(ref _frameWaits);

            if (observation > FrameInitialWaitObservations && (observation & (observation - 1)) != 0)
            {
                return timedOut ? FrameWaitTimedOut : FrameWaitSucceeded;
            }

            var actualMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            var requestedMs = sleepTicks * FrameMillisecondsPerSecond / Stopwatch.Frequency;

            LogPerformance(FormattableString.Invariant(
                $"[performance] IRX-R26-FRAME: observation={observation}; kind={kind}; timeoutMs={timeoutMs}; flags=0x{flags:X}; requestedSleepMs={requestedMs:F3}; elapsedMs={actualMs:F3}; timedOut={timedOut}."));

            return timedOut ? FrameWaitTimedOut : FrameWaitSucceeded;
        }
    }

    private static void SleepFrameTicks(long ticks)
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
                Thread.Sleep((int)Math.Min(int.MaxValue, Math.Floor(milliseconds - FrameSpinTailMilliseconds)));
            }
            else
            {
                // Only the final short interval is spun; no CPU-wide busy wait.
                Thread.SpinWait(FrameSpinIterations);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int FrameStatistics(nint self, ulong token, uint kinds, uint* count, nint output)
    {
        using var timing = BeginTiming(GraphicsStage.FrameStats);

        // Upstream exposes no statistics yet; do not manufacture present timestamps.
        if (count != null)
        {
            *count = 0;
        }

        return 0;
    }

    private static void RegisterFrameMethods(nint* table)
    {
        table[SetFrameIntervalSlot] = (nint)(delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, int>)&SetFrameInterval;

        table[ScheduleFrameEventSlot] = (nint)(delegate* unmanaged[Stdcall]<nint, uint, uint, nint, uint, int>)&ScheduleFrameEvent;

        table[WaitFrameEventSlot] = (nint)(delegate* unmanaged[Stdcall]<nint, uint, uint, nint, uint, ulong*, int>)&WaitFrameEvent;

        table[FrameStatisticsSlot] = (nint)(delegate* unmanaged[Stdcall]<nint, ulong, uint, uint*, nint, int>)&FrameStatistics;
    }
}
