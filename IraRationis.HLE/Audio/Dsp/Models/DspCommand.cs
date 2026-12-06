// /*
//  * @file DspCommand.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Dsp\Models\DspCommand.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Audio.Dsp.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
public unsafe struct DspCommand
{
    public float GainLeft;

    public float GainRight;

    public float* Input;

    public float* Output;

    public ulong Reserved;
}
