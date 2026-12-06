// /*
//  * @file MovieAudioQueueSample.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Movie\MovieAudioQueueSample.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.HLE.Audio.Movie;

internal readonly record struct MovieAudioQueueSample(
    uint Capacity,
    uint Queued,
    uint ReadOffset,
    uint WriteOffset)
{
    internal bool HasCoherentCursors
    {
        get
        {
            return Capacity != 0
                && ReadOffset < Capacity
                && WriteOffset < Capacity
                && ((ulong)WriteOffset + Capacity - ReadOffset) % Capacity == Queued % Capacity;
        }
    }
}
