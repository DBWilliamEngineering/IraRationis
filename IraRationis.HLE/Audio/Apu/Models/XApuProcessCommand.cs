// /*
//  * @file XApuProcessCommand.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Apu\Models\XApuProcessCommand.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Audio.Apu.Models;

[StructLayout(
    layoutKind: LayoutKind.Sequential,
    Pack = 1)]
internal struct XApuProcessCommand
{
    public XApuCommandId Id;

    public float PitchRamp;

    public float TargetPitch;

    public uint FirstFrame;

    public uint FrameCount;

    public uint InputLength;

    public nint Input;

    public uint OutputLength;

    public nint Output;
}
