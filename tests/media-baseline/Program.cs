// /*
//  * @file Program.cs
//  * @path D:\Projects\Emulator\IraRationis\tests\media-baseline\Program.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using IraRationis.Media.Audio;
using IraRationis.Media.Decoding;
using IraRationis.Media.Video;

VerifyPrimitives();

if (args.Length is < 2 or > 3 || (args.Length == 3 && args[2] != "--play"))
{
    Console.WriteLine(value: "Usage: MediaBaseline <ffmpeg.exe> <local clip.mp4> [--play]");

    return 2;
}

var clip = await LocalMediaDecoder.DecodeAsync(
    ffmpegPath: args[0],
    inputPath: args[1]);

var directory = Path.Combine(
    path1: "artifacts",
    path2: "media-baseline",
    path3: $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");

var report = MediaClipInspector.Inspect(
    clip: clip,
    outputDirectory: directory);

Console.WriteLine(
    value:
    $"[media] frames={report.Frames}; unique={report.DistinctFrames}; audioSamples={report.AudioSamples}; peak={report.Peak}");

Console.WriteLine(value: $"[media] Output: {report.OutputDirectory}");

if (report.DistinctFrames < 2 || report.Peak == 0)
{
    throw new InvalidDataException(message: "Expected moving video and non-silent audio in the synthetic fixture.");
}

if (args.Length == 3)
{
    WindowsWaveOutput.Play(
        samples: clip.Pcm,
        sampleRate: clip.SampleRate,
        channels: clip.Channels);
}

return 0;

static void VerifyPrimitives()
{
    var output = new byte[16];

    Nv12Converter.Convert(
        lumaPlane: [16, 235, 16, 235],
        yStride: 2,
        chromaPlane: [128, 128],
        uvStride: 2,
        width: 2,
        height: 2,
        bgra: output,
        outputStride: 8);

    if (!output
            .AsSpan()
            .SequenceEqual(other: new byte[] { 0, 0, 0, 255, 255, 255, 255, 255, 0, 0, 0, 255, 255, 255, 255, 255 }))
    {
        throw new InvalidDataException(message: "NV12 conversion regression.");
    }

    var mixed = new float[4];

    PcmMixer.Mix(
        first: [0.5f, -0.75f, float.NaN, 0.25f],
        second: [0.75f, -0.75f, 0.5f, -0.25f],
        firstGain: 1,
        secondGain: 1,
        output: mixed);

    if (!mixed
            .AsSpan()
            .SequenceEqual(other: [1, -1, 0.5f, 0]))
    {
        throw new InvalidDataException(message: "PCM mixer regression.");
    }

    var wave = PcmMixer.ToWave(
        samples: [short.MinValue, short.MaxValue],
        sampleRate: 48000,
        channels: 2);

    if (wave.Length != 48
        || BinaryPrimitives.ReadInt32LittleEndian(source: wave.AsSpan(start: 40)) != 4
        || BinaryPrimitives.ReadInt16LittleEndian(source: wave.AsSpan(start: 44)) != short.MinValue)
    {
        throw new InvalidDataException(message: "WAVE serialization regression.");
    }

    Console.WriteLine(value: "[media] Primitive checks passed.");
}
