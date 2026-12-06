// /*
//  * @file WorkgroupDpp.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\WorkgroupDpp.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Numerics;
using IraRationis.Shaders.Native;

namespace IraRationis.Shaders.Compute.Workgroups;

// Logical lane routing, independent of host physical warp width. A source snapshot
// is required because the reduction often uses the destination as both inputs.
internal static class WorkgroupDpp
{
    private const int Lanes = IntegerWorkgroupWave.Lanes;

    internal static bool IsSupported(
        Gfx10Instruction instruction)
    {
        if (instruction.Encoding != Gfx10Encoding.Vop2 || instruction.Opcode != 0x25 || instruction.Bytes != 8)
        {
            return false;
        }

        var selector = instruction.Word0 & 511U;

        if (selector is 0xe9 or 0xea)
        {
            return true;
        }

        var control = (instruction.Word1 >> 8) & 511U;

        return selector == 0xfa
            && (instruction.Word1 & 0x00F20000U) == 0
            && (control <= 0xff
                || control is >= 0x101 and <= 0x10f
                    or >= 0x111 and <= 0x11f
                    or >= 0x121 and <= 0x12f
                    or 0x140
                    or 0x141
                    or >= 0x160 and <= 0x16f);
    }

    internal static void Add(
        Gfx10Instruction instruction,
        ulong active,
        Span<uint> vectors)
    {
        if (!IsSupported(instruction: instruction))
        {
            throw new InvalidDataException(message: "Unsupported DPP addition form.");
        }

        var destination = (int)((instruction.Word0 >> 17) & 255U);
        var right = (int)((instruction.Word0 >> 9) & 255U);
        var left = (int)(instruction.Word1 & 255U);
        var registerCount = vectors.Length / Lanes;

        if (Math.Max(
                val1: destination,
                val2: Math.Max(
                    val1: left,
                    val2: right))
            >= registerCount)
        {
            throw new InvalidDataException(message: "DPP operand exceeds VGPR extent.");
        }

        Span<uint> snapshot = stackalloc uint[Lanes];

        vectors
            .Slice(
                start: left * Lanes,
                length: Lanes)
            .CopyTo(destination: snapshot);

        var selector = instruction.Word0 & 511U;
        var modifier = instruction.Word1;
        var eight = selector is 0xe9 or 0xea;

        var fetchInactive = eight
            ? selector == 0xea
            : (modifier & 0x40000U) != 0;

        var boundZero = eight || (modifier & 0x80000U) != 0;

        for (var remaining = active; remaining != 0; remaining &= remaining - 1)
        {
            var lane = BitOperations.TrailingZeroCount(value: remaining);

            if (!eight
                && (((modifier >> (28 + lane / 16)) & 1U) == 0 || ((modifier >> (24 + lane % 16 / 4)) & 1U) == 0))
            {
                continue;
            }

            var source = eight
                ? (lane & ~7) + (int)((modifier >> (8 + 3 * (lane & 7))) & 7U)
                : SourceLane(
                    lane: lane,
                    control: (int)((modifier >> 8) & 511U));

            var valid = source >= 0 && (fetchInactive || (active & (1UL << source)) != 0);

            if (!valid && !boundZero)
            {
                continue;
            }

            var value = valid
                ? snapshot[index: source]
                : 0U;

            vectors[index: destination * Lanes + lane] = unchecked(value + vectors[index: right * Lanes + lane]);
        }
    }

    private static int SourceLane(
        int lane,
        int control)
    {
        var row = lane & ~15;
        var position = lane & 15;

        return control switch
        {
            <= 0xff => (lane & ~3) + ((control >> (2 * (lane & 3))) & 3),
            >= 0x101 and <= 0x10f => position + (control & 15) < 16
                ? lane + (control & 15)
                : -1,
            >= 0x111 and <= 0x11f => position >= (control & 15)
                ? lane - (control & 15)
                : -1,
            >= 0x121 and <= 0x12f => row + ((position - (control & 15)) & 15),
            0x140 => row + 15 - position,
            0x141 => (lane & ~7) + 7 - (lane & 7),
            >= 0x160 and <= 0x16f => row + (position ^ (control & 15)),
            var _ => -1
        };
    }
}
