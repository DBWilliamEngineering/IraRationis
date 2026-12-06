// /*
//  * @file MediaPlaybackSession.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Playback\MediaPlaybackSession.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Diagnostics;
using IraRationis.Media.Audio;
using IraRationis.Media.Decoding.Models;
using IraRationis.Media.Playback.Models;
using IraRationis.Media.Presentation.WindowsVideoWindow;
using IraRationis.Media.Video;

namespace IraRationis.Media.Playback;

/// <summary>Plays a bounded, constant-30-FPS decoded local clip with audio as the master clock.</summary>
public static class MediaPlaybackSession
{
    public static PlaybackResult Play(
        DecodedClip clip)
    {
        ArgumentNullException.ThrowIfNull(argument: clip);

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException();
        }

        if (clip.Width is < 2 or > 1920
            || clip.Height is < 2 or > 1080
            || (clip.Width & 1) != 0
            || (clip.Height & 1) != 0
            || clip.Nv12.Length == 0
            || clip.Nv12.Length > 128 * 1024 * 1024
            || clip.Nv12.Length % clip.FrameBytes != 0
            || clip.FrameCount > 150
            || clip.SampleRate != 48000
            || clip.Channels != 2
            || clip.Pcm.Length == 0
            || clip.Pcm.Length % 2 != 0
            || clip.Pcm.Length > 48000 * 2 * 5)
        {
            throw new InvalidDataException(message: "Invalid bounded playback clip.");
        }

        var duration = clip.Pcm.Length / (double)(clip.SampleRate * clip.Channels);

        if (Math.Abs(value: duration - clip.FrameCount / 30.0) > 1.0 / 30.0)
        {
            throw new InvalidDataException(message: "Video and PCM durations disagree by more than one frame.");
        }

        using var window = new WindowsVideoWindow(
            width: clip.Width,
            height: clip.Height);

        using var audio = new WindowsPcmClock(clip: clip);

        var pixels = new byte[checked(clip.Width * clip.Height * 4)];
        var ySize = clip.Width * clip.Height;
        var last = -1;
        var presented = 0;
        var skipped = 0;
        var position = 0.0;
        var timer = Stopwatch.StartNew();

        audio.Start();

        while (window.Pump())
        {
            if (timer.Elapsed.TotalSeconds > duration + 5)
            {
                throw new TimeoutException(message: "Audio playback did not complete within the bounded deadline.");
            }

            var done = audio.Done;

            position = Math.Max(
                val1: position,
                val2: audio.Seconds);

            var index = Math.Min(
                val1: clip.FrameCount - 1,
                val2: (int)(position * 30));

            if (index != last)
            {
                var frame = clip.GetFrame(index: index);

                Nv12Converter.Convert(
                    lumaPlane: frame[..ySize],
                    yStride: clip.Width,
                    chromaPlane: frame[ySize..],
                    uvStride: clip.Width,
                    width: clip.Width,
                    height: clip.Height,
                    bgra: pixels,
                    outputStride: clip.Width * 4);

                skipped += index - last - 1;

                last = index;

                if (window.Draw(pixels: pixels))
                {
                    presented++;
                }
            }
            else
            {
                // Repaint after resize or uncover even if the device clock has not advanced.
                window.Draw(pixels: pixels);
            }

            if (done)
            {
                return new PlaybackResult(
                    PresentedFrames: presented,
                    SkippedFrames: skipped,
                    Cancelled: false,
                    AudioSeconds: position);
            }

            Thread.Sleep(millisecondsTimeout: 5);
        }

        return new PlaybackResult(
            PresentedFrames: presented,
            SkippedFrames: skipped,
            Cancelled: true,
            AudioSeconds: position);
    }
}
