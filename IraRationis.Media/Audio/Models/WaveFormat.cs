// /*
//  * @file WaveFormat.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Audio\Models\WaveFormat.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Media.Audio.Models;

[StructLayout(
    layoutKind: LayoutKind.Sequential,
    Pack = 2)]
internal struct WaveFormat
{
    public ushort Tag;

    public ushort Channels;

    public uint SamplesPerSecond;

    public uint AverageBytesPerSecond;

    public ushort BlockAlign;

    public ushort BitsPerSample;

    public ushort ExtraSize;
}
