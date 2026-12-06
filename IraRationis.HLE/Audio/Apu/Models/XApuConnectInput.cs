// /*
//  * @file XApuConnectInput.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Apu\Models\XApuConnectInput.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Audio.Apu.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct XApuConnectInput
{
    public uint Processing;

    public uint Streams;

    public uint CommandsPerStream;

    public uint Memory;

    public uint FramesPerOutput;

    public uint Options;
}
