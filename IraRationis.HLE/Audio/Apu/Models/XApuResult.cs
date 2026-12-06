// /*
//  * @file XApuResult.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Apu\Models\XApuResult.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Audio.Apu.Models;

[StructLayout(
    layoutKind: LayoutKind.Sequential,
    Pack = 1)]
internal struct XApuResult
{
    public XApuCommandId Id;

    public uint State;

    public ulong StateData;

    public ulong Microseconds;

    public int Error;

    public uint Frames;

    public uint OutputLength;

    public nint Output;

    public float Pitch;

    public uint InputLength;

    public nint Input;
}
