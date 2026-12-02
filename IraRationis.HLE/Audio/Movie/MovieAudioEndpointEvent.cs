/*
 * @file MovieAudioEndpointEvent.cs
 * @description Tracks signal timing for one observed endpoint event binding.
 * @author Damon William
 * @date 2026-11-28
 */

namespace IraRationis.HLE.Audio.Movie;

internal sealed class MovieAudioEndpointEvent(nint handle, nint mixerState, long generation)
{
    private long _lastSignal;
    private long _signals;

    internal nint Handle
    {
        get;
    } = handle;

    internal nint MixerState
    {
        get;
    } = mixerState;

    internal long Generation
    {
        get;
    } = generation;

    internal long LastSignal
    {
        get
        {
            return Interlocked.Read(ref _lastSignal);
        }
    }

    internal long Signals
    {
        get
        {
            return Interlocked.Read(ref _signals);
        }
    }

    internal long RecordSignal(long timestamp)
    {
        Interlocked.Increment(ref _signals);

        for (var previous = Volatile.Read(ref _lastSignal);
             timestamp > previous;
             previous = Volatile.Read(ref _lastSignal))
        {
            if (Interlocked.CompareExchange(ref _lastSignal, timestamp, previous) == previous)
            {
                return previous;
            }
        }

        return 0;
    }
}
