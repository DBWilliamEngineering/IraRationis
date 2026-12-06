// /*
//  * @file CountingPcmSink.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Diagnostics\CountingPcmSink.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using IraRationis.Media.Audio;

namespace IraRationis.Cli.Diagnostics;

internal sealed class CountingPcmSink(
    WindowsPcmMonitor monitor) : IPcmPacketSink
{
    private long _accepted;

    private long _frames;

    private long _observed;

    internal long Observed
    {
        get
        {
            return Interlocked.Read(location: ref _observed);
        }
    }

    internal long Frames
    {
        get
        {
            return Interlocked.Read(location: ref _frames);
        }
    }

    internal long Accepted
    {
        get
        {
            return Interlocked.Read(location: ref _accepted);
        }
    }

    public bool TrySubmit(
        ReadOnlySpan<short> samples,
        int channels)
    {
        Interlocked.Increment(location: ref _observed);

        Interlocked.Add(
            location1: ref _frames,
            value: samples.Length / channels);

        if (!monitor.TrySubmit(
                samples: samples,
                channels: channels))
        {
            return false;
        }

        Interlocked.Increment(location: ref _accepted);

        return true;
    }
}
