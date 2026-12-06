// /*
//  * @file DspStreamDescription.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Dsp\Models\DspStreamDescription.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Audio.Dsp.Models;

[StructLayout(
    layoutKind: LayoutKind.Sequential,
    Pack = 1)]
public unsafe struct DspStreamDescription
{
    public uint Kind;

    public uint Options;

    public uint Frames;

    public uint Channels;

    public uint ImpulseResponseFloats;

    public float* ImpulseResponse;
}
