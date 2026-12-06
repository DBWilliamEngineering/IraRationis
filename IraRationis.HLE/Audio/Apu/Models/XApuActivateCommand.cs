// /*
//  * @file XApuActivateCommand.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Apu\Models\XApuActivateCommand.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Audio.Apu.Models;

[StructLayout(
    layoutKind: LayoutKind.Sequential,
    Pack = 1)]
internal struct XApuActivateCommand
{
    public XApuCommandId Id;

    public uint Channels;

    public uint InitLength;

    public nint Init;

    public float StartPitch;

    public uint ProcessingLength;

    public nint Processing;
}
