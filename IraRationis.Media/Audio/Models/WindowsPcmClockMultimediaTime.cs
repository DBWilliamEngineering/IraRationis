// /*
//  * @file WindowsPcmClockMultimediaTime.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Audio\Models\WindowsPcmClockMultimediaTime.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Media.Audio.Models;

[StructLayout(
    layoutKind: LayoutKind.Explicit,
    Size = 12)]
internal struct WindowsPcmClockMultimediaTime
{
    [FieldOffset(offset: 0)] public uint Type;

    [FieldOffset(offset: 4)] public uint Value;
}
