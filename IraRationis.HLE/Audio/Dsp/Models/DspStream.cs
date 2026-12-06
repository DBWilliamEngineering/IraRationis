// /*
//  * @file DspStream.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Dsp\Models\DspStream.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Audio.Dsp.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
public unsafe struct DspStream
{
    public DspHandle* Owner;

    public uint Frames;

    public uint Channels;

    public DspStatus Status;
}
