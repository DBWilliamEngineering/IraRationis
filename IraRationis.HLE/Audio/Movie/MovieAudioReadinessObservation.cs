// /*
//  * @file MovieAudioReadinessObservation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Movie\MovieAudioReadinessObservation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.HLE.Audio.Movie;

internal enum MovieAudioReadinessObservation
{
    Unavailable,

    Suspended,

    Disabled,

    QueueBelowRequiredSpace,

    SpaceAvailableAfterReturn,

    Count
}
