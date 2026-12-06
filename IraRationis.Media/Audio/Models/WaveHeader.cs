// /*
//  * @file WaveHeader.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Audio\Models\WaveHeader.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Media.Audio.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct WaveHeader
{
    public nint Data;

    public uint Length;

    public uint Recorded;

    public nuint User;

    public uint Flags;

    public uint Loops;

    public nint Next;

    public nuint Reserved;
}
