// /*
//  * @file MovieAudioTrack.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Movie\MovieAudioTrack.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Diagnostics;
using System.Globalization;

namespace IraRationis.HLE.Audio.Movie;

internal sealed class MovieAudioTrack(
    int id,
    uint sampleRate,
    uint channels,
    uint blockBytes,
    uint primeBytes,
    nint movie)
{
    private const int ReadyRefusalSampleMask = 63;

    private const int ReadySuccessSampleMask = 3;

    private const int ReadyRefusalSampleLimit = 16_384;

    private readonly Lock _queueGate = new();

    private readonly long[] _readinessSamples = new long[(int)MovieAudioReadinessObservation.Count];

    private long _acceptedBytes;

    private long _cursorInconsistencies;

    private long _emptyQueueSamples;

    private long _lastAcceptance;

    private MovieAudioQueueSample _latestQueue;

    private long _latestQueueTimestamp;

    private long _longestGap;

    private long _notReadyCalls;

    private long _queueSamples;

    private long _readyCalls;

    private long _readySuccesses;

    private long _rejectedUnlocks;

    private long _reportedReadyCalls = -1;

    private long _reportedUnlockCalls = -1;

    private long _unlockCalls;

    internal nint Movie
    {
        get;
    } = movie;

    internal bool RecordReady(
        bool ready)
    {
        Interlocked.Increment(location: ref _readyCalls);

        if (ready)
        {
            var succeeded = Interlocked.Increment(location: ref _readySuccesses);

            return succeeded <= ReadyRefusalSampleLimit
                && (succeeded <= 4 || (succeeded & ReadySuccessSampleMask) == 0);
        }

        var refused = Interlocked.Increment(location: ref _notReadyCalls);

        return refused <= ReadyRefusalSampleLimit && (refused <= 4 || (refused & ReadyRefusalSampleMask) == 0);
    }

    internal void RecordReadyObservation(
        nint channel,
        bool ready)
    {
        var observation = MovieAudioReadinessProbe.Capture(
            channel: channel,
            blockBytes: blockBytes,
            sample: out var sample);

        if (!ready)
        {
            Interlocked.Increment(location: ref _readinessSamples[(int)observation]);
        }

        if (sample.Capacity == 0)
        {
            return;
        }

        lock (_queueGate)
        {
            _latestQueue = sample;
            _latestQueueTimestamp = Stopwatch.GetTimestamp();
            _queueSamples++;

            if (sample.HasCoherentCursors)
            {
                if (sample.Queued == 0)
                {
                    _emptyQueueSamples++;
                }
            }
            else
            {
                _cursorInconsistencies++;
            }
        }
    }

    internal void RecordUnlock(
        bool accepted,
        uint bytes)
    {
        Interlocked.Increment(location: ref _unlockCalls);

        if (!accepted)
        {
            Interlocked.Increment(location: ref _rejectedUnlocks);

            return;
        }

        if (bytes == 0)
        {
            return;
        }

        Interlocked.Add(
            location1: ref _acceptedBytes,
            value: bytes);

        var current = Stopwatch.GetTimestamp();

        var previous = Interlocked.Exchange(
            location1: ref _lastAcceptance,
            value: current);

        if (previous == 0)
        {
            return;
        }

        var gap = current - previous;

        for (var longest = Volatile.Read(location: ref _longestGap);
             gap > longest;
             longest = Volatile.Read(location: ref _longestGap))
        {
            if (Interlocked.CompareExchange(
                    location1: ref _longestGap,
                    value: gap,
                    comparand: longest)
                == longest)
            {
                break;
            }
        }
    }

    internal string? TakeReport(
        long now)
    {
        var ready = Interlocked.Read(location: ref _readyCalls);
        var unlocks = Interlocked.Read(location: ref _unlockCalls);

        if (ready == _reportedReadyCalls && unlocks == _reportedUnlockCalls)
        {
            return null;
        }

        _reportedReadyCalls = ready;
        _reportedUnlockCalls = unlocks;

        var lastAcceptance = Volatile.Read(location: ref _lastAcceptance);

        var sinceLast = lastAcceptance == 0
            ? 0
            : Math.Max(
                val1: 0,
                val2: Stopwatch.GetElapsedTime(
                        startingTimestamp: lastAcceptance,
                        endingTimestamp: now)
                    .TotalMilliseconds);

        var longest = Stopwatch.GetElapsedTime(
                startingTimestamp: 0,
                endingTimestamp: Volatile.Read(location: ref _longestGap))
            .TotalMilliseconds;

        MovieAudioQueueSample queue;
        long queueTimestamp, queueSamples, emptyQueueSamples, cursorInconsistencies;

        lock (_queueGate)
        {
            queue = _latestQueue;
            queueTimestamp = _latestQueueTimestamp;
            queueSamples = _queueSamples;
            emptyQueueSamples = _emptyQueueSamples;
            cursorInconsistencies = _cursorInconsistencies;
        }

        var queueAge = queueTimestamp == 0
            ? -1
            : Math.Max(
                val1: 0,
                val2: Stopwatch.GetElapsedTime(
                        startingTimestamp: queueTimestamp,
                        endingTimestamp: now)
                    .TotalMilliseconds);

        var unavailable = ReadObservationCount(observation: MovieAudioReadinessObservation.Unavailable);
        var suspended = ReadObservationCount(observation: MovieAudioReadinessObservation.Suspended);
        var disabled = ReadObservationCount(observation: MovieAudioReadinessObservation.Disabled);

        var insufficientSpace
            = ReadObservationCount(observation: MovieAudioReadinessObservation.QueueBelowRequiredSpace);

        var spaceAvailable
            = ReadObservationCount(observation: MovieAudioReadinessObservation.SpaceAvailableAfterReturn);

        return string.Create(
            provider: CultureInfo.InvariantCulture,
            handler:
            $"track={id}; rate={sampleRate}; channels={channels}; blockBytes={blockBytes}; primeBytes={primeBytes}; "
            + $"readyCalls={ready}; notReadyCalls={Interlocked.Read(location: ref _notReadyCalls)}; unlocks={unlocks}; "
            + $"rejectedUnlocks={Interlocked.Read(location: ref _rejectedUnlocks)}; acceptedBytes={Interlocked.Read(location: ref _acceptedBytes)}; "
            + $"longestGapMs={longest:F2}; sinceLastAcceptanceMs={sinceLast:F2}; "
            + $"refusalSamplesUnavailable={unavailable}; refusalSamplesSuspended={suspended}; "
            + $"refusalSamplesDisabled={disabled}; refusalSamplesInsufficientSpace={insufficientSpace}; "
            + $"refusalSamplesSpaceAvailableAfterReturn={spaceAvailable}; "
            + $"queueSamples={queueSamples}; emptyQueueSamples={emptyQueueSamples}; cursorInconsistencies={cursorInconsistencies}; "
            + $"lastQueuedBytes={queue.Queued}; lastQueueCapacityBytes={queue.Capacity}; lastQueueAgeMs={queueAge:F2}; "
            + $"lastQueueReadOffset={queue.ReadOffset}; lastQueueWriteOffset={queue.WriteOffset}; lastQueueCursorsCoherent={queue.HasCoherentCursors}");
    }

    private long ReadObservationCount(
        MovieAudioReadinessObservation observation)
    {
        return Interlocked.Read(location: ref _readinessSamples[(int)observation]);
    }
}
