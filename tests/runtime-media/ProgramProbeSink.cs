// /*
//  * @file ProgramProbeSink.cs
//  * @path D:\Projects\Emulator\IraRationis\tests\runtime-media\ProgramProbeSink.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.Media.Audio;

namespace RuntimeMedia;

internal sealed class ProgramProbeSink(
    WindowsPcmMonitor? monitor) : IPcmPacketSink
{
    public int Packets
    {
        get;

        private set;
    }

    public int Frames
    {
        get;

        private set;
    }

    public int Peak
    {
        get;

        private set;
    }

    public short[] LastPacket
    {
        get;

        private set;
    } = [];

    public bool TrySubmit(
        ReadOnlySpan<short> samples,
        int channels)
    {
        LastPacket = samples.ToArray();

        Packets++;

        Frames += samples.Length / channels;

        foreach (var sample in samples)
        {
            Peak = Math.Max(
                val1: Peak,
                val2: Math.Abs(value: (int)sample));
        }

        return monitor?.TrySubmit(
                samples: samples,
                channels: channels)
            ?? true;
    }
}
