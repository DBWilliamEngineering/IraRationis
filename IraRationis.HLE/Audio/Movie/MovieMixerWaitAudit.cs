// /*
//  * @file MovieMixerWaitAudit.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Movie\MovieMixerWaitAudit.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Diagnostics;
using System.Globalization;

namespace IraRationis.HLE.Audio.Movie;

internal sealed class MovieMixerWaitAudit
{
    internal const uint MaximumTimedWaitMilliseconds = 16;

    private static readonly long MixerQuantumTicks = (Stopwatch.Frequency * 256 + 47_999) / 48_000;

    private long _elapsedTicks;

    private long _lateByQuantum;

    private long _maximumOvershootTicks;

    private long _preciseFallbacks;

    private long _preciseWaits;

    private long _reportedWaits;

    private long _reportedYields;

    private long _requestedMilliseconds;

    private long _waits;

    private long _yields;

    internal void RecordYield()
    {
        Interlocked.Increment(location: ref _yields);
    }

    internal void RecordWait(
        uint requestedMilliseconds,
        long elapsedTicks,
        bool triedPrecise,
        bool usedPrecise)
    {
        var overshoot = elapsedTicks - requestedMilliseconds * Stopwatch.Frequency / 1_000;

        Interlocked.Add(
            location1: ref _requestedMilliseconds,
            value: requestedMilliseconds);

        Interlocked.Add(
            location1: ref _elapsedTicks,
            value: elapsedTicks);

        if (triedPrecise)
        {
            if (usedPrecise)
            {
                Interlocked.Increment(location: ref _preciseWaits);
            }
            else
            {
                Interlocked.Increment(location: ref _preciseFallbacks);
            }
        }

        if (overshoot >= MixerQuantumTicks)
        {
            Interlocked.Increment(location: ref _lateByQuantum);
        }

        for (var maximum = Volatile.Read(location: ref _maximumOvershootTicks);
             overshoot > maximum;
             maximum = Volatile.Read(location: ref _maximumOvershootTicks))
        {
            if (Interlocked.CompareExchange(
                    location1: ref _maximumOvershootTicks,
                    value: overshoot,
                    comparand: maximum)
                == maximum)
            {
                break;
            }
        }

        Interlocked.Increment(location: ref _waits);
    }

    internal string? TakeReport()
    {
        var yields = Interlocked.Read(location: ref _yields);
        var waits = Interlocked.Read(location: ref _waits);

        if (yields == _reportedYields && waits == _reportedWaits)
        {
            return null;
        }

        _reportedYields = yields;
        _reportedWaits = waits;

        var elapsedMilliseconds = Stopwatch.GetElapsedTime(
                startingTimestamp: 0,
                endingTimestamp: Interlocked.Read(location: ref _elapsedTicks))
            .TotalMilliseconds;

        var maximumOvershoot =
            Stopwatch.GetElapsedTime(
                    startingTimestamp: 0,
                    endingTimestamp: Interlocked.Read(location: ref _maximumOvershootTicks))
                .TotalMilliseconds;

        return string.Create(
            provider: CultureInfo.InvariantCulture,
            handler:
            $"mixerYields={yields}; mixerTimedWaits={waits}; mixerRequestedMs={Interlocked.Read(location: ref _requestedMilliseconds)}; "
            + $"mixerElapsedMs={elapsedMilliseconds:F2}; mixerLateByQuantum={Interlocked.Read(location: ref _lateByQuantum)}; "
            + $"mixerMaxOvershootMs={maximumOvershoot:F2}; mixerPreciseWaits={Interlocked.Read(location: ref _preciseWaits)}; "
            + $"mixerPreciseFallbacks={Interlocked.Read(location: ref _preciseFallbacks)}");
    }
}
