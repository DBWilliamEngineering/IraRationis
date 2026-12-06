// /*
//  * @file PcmChannelConversion.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Audio\PcmChannelConversion.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace IraRationis.Media.Audio;

/// <summary>Exact signed PCM16 to planar float conversion. No resampling, mixing or gain changes.</summary>
public static class PcmChannelConversion
{
    private const float Scale = 1.0f / 32768.0f;

    public static void ConvertStereoPlanar(
        ReadOnlySpan<short> source,
        Span<float> destination)
    {
        if ((source.Length & 1) != 0
            || source.Length != destination.Length
            || MemoryMarshal
                .AsBytes(span: source)
                .Overlaps(other: MemoryMarshal.AsBytes(span: destination)))
        {
            throw new ArgumentException(message: "Invalid stereo PCM spans.");
        }

        var frames = source.Length / 2;
        var left = destination[..frames];
        var right = destination[frames..];
        var index = 0;

        // Each 32-bit lane is two little-endian signed 16-bit samples.
        // Sign-extend each half before exact int-to-float conversion.
        if (Sse2.IsSupported)
        {
            var scale = Vector128.Create(value: Scale);
            ref var input = ref MemoryMarshal.GetReference(span: source);
            ref var leftOutput = ref MemoryMarshal.GetReference(span: left);
            ref var rightOutput = ref MemoryMarshal.GetReference(span: right);

            for (; index <= frames - 4; index += 4)
            {
                var packed = Vector128
                    .LoadUnsafe(
                        source: ref input,
                        elementOffset: (nuint)(index * 2))
                    .AsInt32();

                var low = Sse2.ShiftRightArithmetic(
                    value: Sse2
                        .ShiftLeftLogical(
                            value: packed.AsUInt32(),
                            count: 16)
                        .AsInt32(),
                    count: 16);

                var high = Sse2.ShiftRightArithmetic(
                    value: packed,
                    count: 16);

                Sse
                    .Multiply(
                        left: Sse2.ConvertToVector128Single(value: low),
                        right: scale)
                    .StoreUnsafe(
                        destination: ref leftOutput,
                        elementOffset: (nuint)index);

                Sse
                    .Multiply(
                        left: Sse2.ConvertToVector128Single(value: high),
                        right: scale)
                    .StoreUnsafe(
                        destination: ref rightOutput,
                        elementOffset: (nuint)index);
            }
        }

        for (; index < frames; index++)
        {
            left[index: index] = source[index: index * 2] * Scale;
            right[index: index] = source[index: index * 2 + 1] * Scale;
        }
    }

    // Authored test; verifies the SIMD path and every possible remainder length
    // against the scalar contract, with guard values outside the output slice.
    public static void VerifyContracts()
    {
        var random = new Random(Seed: 91027);
        Span<short> source = stackalloc short[136];
        Span<float> destination = stackalloc float[138];

        for (var frames = 0; frames <= 68; frames++)
        {
            for (var sample = 0; sample < frames * 2; sample++)
            {
                source[index: sample] = (short)random.Next(
                    minValue: short.MinValue,
                    maxValue: short.MaxValue + 1);
            }

            if (frames >= 2)
            {
                source[index: 0] = short.MinValue;
                source[index: 1] = short.MaxValue;
                source[index: 2] = -1;
                source[index: 3] = 0;
            }

            destination.Fill(value: 17.0f);

            ConvertStereoPlanar(
                source: source[..(frames * 2)],
                destination: destination.Slice(
                    start: 1,
                    length: frames * 2));

            if (destination[index: 0] != 17.0f || destination[index: frames * 2 + 1] != 17.0f)
            {
                throw new InvalidOperationException(message: "PCM planar conversion wrote beyond the destination.");
            }

            for (var frame = 0; frame < frames; frame++)
            {
                if (destination[index: 1 + frame] != source[index: frame * 2] * Scale
                    || destination[index: 1 + frames + frame] != source[index: frame * 2 + 1] * Scale)
                {
                    throw new InvalidOperationException(
                        message: "PCM planar conversion changed channel order or sample value.");
                }
            }
        }
    }
}
