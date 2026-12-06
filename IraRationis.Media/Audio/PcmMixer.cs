// /*
//  * @file PcmMixer.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Audio\PcmMixer.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;

namespace IraRationis.Media.Audio;

/// <summary>Mixes equal-length interleaved float PCM streams with explicit gain and saturation.</summary>
public static class PcmMixer
{
    public static void Mix(
        ReadOnlySpan<float> first,
        ReadOnlySpan<float> second,
        float firstGain,
        float secondGain,
        Span<float> output)
    {
        if (first.Length != second.Length
            || output.Length != first.Length
            || !float.IsFinite(f: firstGain)
            || !float.IsFinite(f: secondGain))
        {
            throw new ArgumentException(message: "Incompatible streams or gains.");
        }

        if ((first.Overlaps(
                    other: output,
                    elementOffset: out var firstOffset)
                && firstOffset != 0)
            || (second.Overlaps(
                    other: output,
                    elementOffset: out var secondOffset)
                && secondOffset != 0))
        {
            throw new ArgumentException(message: "Partial overlap is unsupported.");
        }

        for (var index = 0; index < output.Length; index++)
        {
            var firstSample = float.IsFinite(f: first[index: index])
                ? first[index: index]
                : 0;

            var secondSample = float.IsFinite(f: second[index: index])
                ? second[index: index]
                : 0;

            var mixed = (double)firstSample * firstGain + (double)secondSample * secondGain;

            output[index: index] = (float)Math.Clamp(
                value: mixed,
                min: -1,
                max: 1);
        }
    }

    public static byte[] ToWave(
        ReadOnlySpan<short> samples,
        int sampleRate,
        int channels)
    {
        if (sampleRate is < 8000 or > 192000
            || channels is < 1 or > 2
            || samples.IsEmpty
            || samples.Length % channels != 0)
        {
            throw new ArgumentException(message: "Invalid PCM format or sample count.");
        }

        var dataBytes = checked(samples.Length * 2);
        var wave = new byte[checked(44 + dataBytes)];

        "RIFF"u8.CopyTo(destination: wave);

        BinaryPrimitives.WriteInt32LittleEndian(
            destination: wave.AsSpan(start: 4),
            value: wave.Length - 8);

        "WAVEfmt "u8.CopyTo(destination: wave.AsSpan(start: 8));

        BinaryPrimitives.WriteInt32LittleEndian(
            destination: wave.AsSpan(start: 16),
            value: 16);

        BinaryPrimitives.WriteUInt16LittleEndian(
            destination: wave.AsSpan(start: 20),
            value: 1);

        BinaryPrimitives.WriteUInt16LittleEndian(
            destination: wave.AsSpan(start: 22),
            value: (ushort)channels);

        BinaryPrimitives.WriteInt32LittleEndian(
            destination: wave.AsSpan(start: 24),
            value: sampleRate);

        BinaryPrimitives.WriteInt32LittleEndian(
            destination: wave.AsSpan(start: 28),
            value: sampleRate * channels * 2);

        BinaryPrimitives.WriteUInt16LittleEndian(
            destination: wave.AsSpan(start: 32),
            value: (ushort)(channels * 2));

        BinaryPrimitives.WriteUInt16LittleEndian(
            destination: wave.AsSpan(start: 34),
            value: 16);

        "data"u8.CopyTo(destination: wave.AsSpan(start: 36));

        BinaryPrimitives.WriteInt32LittleEndian(
            destination: wave.AsSpan(start: 40),
            value: dataBytes);

        for (var index = 0; index < samples.Length; index++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(
                destination: wave.AsSpan(start: 44 + index * 2),
                value: samples[index: index]);
        }

        return wave;
    }
}
