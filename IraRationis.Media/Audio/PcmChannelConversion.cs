// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace IraRationis.Media.Audio;

/// <summary>Exact signed PCM16 to planar float conversion. No resampling, mixing or gain changes.</summary>
public static class PcmChannelConversion
{
    private const float Scale = 1.0f / 32768.0f;

    public static void ConvertStereoPlanar(ReadOnlySpan<short> source, Span<float> destination)
    {
        if ((source.Length & 1) != 0 || source.Length != destination.Length ||
            MemoryMarshal.AsBytes(source).Overlaps(MemoryMarshal.AsBytes(destination)))
        {
            throw new ArgumentException("Invalid stereo PCM spans.");
        }

        var frames = source.Length / 2;
        var left = destination[..frames];
        var right = destination[frames..];
        var index = 0;

        // Each 32-bit lane is two little-endian signed 16-bit samples.
        // Sign-extend each half before exact int-to-float conversion.
        if (Sse2.IsSupported)
        {
            var scale = Vector128.Create(Scale);
            ref var input = ref MemoryMarshal.GetReference(source);
            ref var leftOutput = ref MemoryMarshal.GetReference(left);
            ref var rightOutput = ref MemoryMarshal.GetReference(right);

            for (; index <= frames - 4; index += 4)
            {
                var packed = Vector128.LoadUnsafe(ref input, (nuint)(index * 2)).AsInt32();
                var low = Sse2.ShiftRightArithmetic(Sse2.ShiftLeftLogical(packed.AsUInt32(), 16).AsInt32(), 16);
                var high = Sse2.ShiftRightArithmetic(packed, 16);
                Sse.Multiply(Sse2.ConvertToVector128Single(low), scale).StoreUnsafe(ref leftOutput, (nuint)index);
                Sse.Multiply(Sse2.ConvertToVector128Single(high), scale).StoreUnsafe(ref rightOutput, (nuint)index);
            }
        }

        for (; index < frames; index++)
        {
            left[index] = source[index * 2] * Scale;
            right[index] = source[index * 2 + 1] * Scale;
        }
    }

    // Authored test; verifies the SIMD path and every possible remainder length
    // against the scalar contract, with guard values outside the output slice.
    public static void VerifyContracts()
    {
        var random = new Random(91027);
        Span<short> source = stackalloc short[136];
        Span<float> destination = stackalloc float[138];

        for (var frames = 0; frames <= 68; frames++)
        {
            for (var sample = 0; sample < frames * 2; sample++)
            {
                source[sample] = (short)random.Next(short.MinValue, short.MaxValue + 1);
            }

            if (frames >= 2)
            {
                source[0] = short.MinValue;
                source[1] = short.MaxValue;
                source[2] = -1;
                source[3] = 0;
            }

            destination.Fill(17.0f);
            ConvertStereoPlanar(source[..(frames * 2)], destination.Slice(1, frames * 2));

            if (destination[0] != 17.0f || destination[frames * 2 + 1] != 17.0f)
            {
                throw new InvalidOperationException("PCM planar conversion wrote beyond the destination.");
            }

            for (var frame = 0; frame < frames; frame++)
            {
                if (destination[1 + frame] != source[frame * 2] * Scale ||
                    destination[1 + frames + frame] != source[frame * 2 + 1] * Scale)
                {
                    throw new InvalidOperationException("PCM planar conversion changed channel order or sample value.");
                }
            }
        }
    }
}
