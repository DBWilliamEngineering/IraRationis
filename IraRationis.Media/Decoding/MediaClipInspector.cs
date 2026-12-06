// /*
//  * @file MediaClipInspector.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Decoding\MediaClipInspector.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Security.Cryptography;
using IraRationis.Media.Audio;
using IraRationis.Media.Decoding.Models;
using IraRationis.Media.Video;

namespace IraRationis.Media.Decoding;

/// <summary>Writes bounded, independent media inspection results. No guest callbacks or runtime state.</summary>
public static class MediaClipInspector
{
    public static MediaInspection Inspect(
        DecodedClip clip,
        string outputDirectory)
    {
        ArgumentNullException.ThrowIfNull(argument: clip);

        if (clip.Width is < 2 or > 1920
            || clip.Height is < 2 or > 1080
            || (clip.Width & 1) != 0
            || (clip.Height & 1) != 0
            || clip.Nv12.Length == 0
            || clip.Nv12.Length % clip.FrameBytes != 0
            || clip.Nv12.Length > 128 * 1024 * 1024
            || clip.Pcm.Length > 48000 * 2 * 5
            || clip.SampleRate != 48000
            || clip.Channels != 2)
        {
            throw new InvalidDataException(message: "Invalid bounded media clip.");
        }

        var wave = PcmMixer.ToWave(
            samples: clip.Pcm,
            sampleRate: clip.SampleRate,
            channels: clip.Channels);

        var directory = Path.GetFullPath(path: outputDirectory);

        Directory.CreateDirectory(path: directory);

        var pixels = new byte[checked(clip.Width * clip.Height * 4)];
        var hashes = new HashSet<string>(comparer: StringComparer.Ordinal);
        var yBytes = clip.Width * clip.Height;

        for (var index = 0; index < clip.FrameCount; index++)
        {
            var frame = clip.GetFrame(index: index);

            Nv12Converter.Convert(
                lumaPlane: frame[..yBytes],
                yStride: clip.Width,
                chromaPlane: frame[yBytes..],
                uvStride: clip.Width,
                width: clip.Width,
                height: clip.Height,
                bgra: pixels,
                outputStride: clip.Width * 4);

            hashes.Add(item: Convert.ToHexString(inArray: SHA256.HashData(source: pixels)));

            if (index == 0 || index == clip.FrameCount / 2 || index == clip.FrameCount - 1)
            {
                WriteBitmap(
                    path: Path.Combine(
                        path1: directory,
                        path2: $"media-frame-{index:D3}.bmp"),
                    width: clip.Width,
                    height: clip.Height,
                    pixels: pixels);
            }
        }

        using (var stream = new FileStream(
                   path: Path.Combine(
                       path1: directory,
                       path2: "media-output.wav"),
                   mode: FileMode.CreateNew))
        {
            stream.Write(buffer: wave);
        }

        var peak = 0;

        foreach (var sample in clip.Pcm)
        {
            peak = Math.Max(
                val1: peak,
                val2: Math.Abs(value: (int)sample));
        }

        return new MediaInspection(
            Frames: clip.FrameCount,
            DistinctFrames: hashes.Count,
            AudioSamples: clip.Pcm.Length,
            Peak: peak,
            SampleRate: clip.SampleRate,
            Channels: clip.Channels,
            OutputDirectory: directory);
    }

    private static void WriteBitmap(
        string path,
        int width,
        int height,
        byte[] pixels)
    {
        using var stream = new FileStream(
            path: path,
            mode: FileMode.CreateNew);

        using var writer = new BinaryWriter(output: stream);

        writer.Write(value: (ushort)0x4D42);

        writer.Write(value: checked(54 + pixels.Length));

        writer.Write(value: 0);

        writer.Write(value: 54);

        writer.Write(value: 40);

        writer.Write(value: width);

        writer.Write(value: -height);

        writer.Write(value: (ushort)1);

        writer.Write(value: (ushort)32);

        writer.Write(value: 0);

        writer.Write(value: pixels.Length);

        writer.Write(value: 0);

        writer.Write(value: 0);

        writer.Write(value: 0);

        writer.Write(value: 0);

        writer.Write(buffer: pixels);
    }
}
