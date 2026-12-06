// /*
//  * @file MovieAudioEndpointEvent.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Movie\MovieAudioEndpointEvent.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file MovieAudioEndpointEvent.cs
 * @description Tracks signal timing for one observed endpoint event binding.
 * @author Damon William
 * @date 2026-11-28
 */

namespace IraRationis.HLE.Audio.Movie;

internal sealed class MovieAudioEndpointEvent(
    nint handle,
    nint mixerState,
    long generation)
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
            return Interlocked.Read(location: ref _lastSignal);
        }
    }

    internal long Signals
    {
        get
        {
            return Interlocked.Read(location: ref _signals);
        }
    }

    internal long RecordSignal(
        long timestamp)
    {
        Interlocked.Increment(location: ref _signals);

        for (var previous = Volatile.Read(location: ref _lastSignal);
             timestamp > previous;
             previous = Volatile.Read(location: ref _lastSignal))
        {
            if (Interlocked.CompareExchange(
                    location1: ref _lastSignal,
                    value: timestamp,
                    comparand: previous)
                == previous)
            {
                return previous;
            }
        }

        return 0;
    }
}
