// /*
//  * @file DecodedClip.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Decoding\Models\DecodedClip.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Media.Decoding.Models;

public sealed record DecodedClip(
    int Width,
    int Height,
    byte[] Nv12,
    short[] Pcm,
    int SampleRate,
    int Channels)
{
    public int FrameBytes
    {
        get
        {
            return checked(Width * Height * 3 / 2);
        }
    }

    public int FrameCount
    {
        get
        {
            return Nv12.Length / FrameBytes;
        }
    }

    public ReadOnlySpan<byte> GetFrame(
        int index)
    {
        return (uint)index >= (uint)FrameCount
            ? throw new ArgumentOutOfRangeException(paramName: nameof(index))
            : Nv12.AsSpan(
                start: index * FrameBytes,
                length: FrameBytes);
    }
}
