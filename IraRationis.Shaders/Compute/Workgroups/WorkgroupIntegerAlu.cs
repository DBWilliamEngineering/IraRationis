// /*
//  * @file WorkgroupIntegerAlu.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\WorkgroupIntegerAlu.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.Shaders.Native;

namespace IraRationis.Shaders.Compute.Workgroups;

internal static class WorkgroupIntegerAlu
{
    internal static bool Compare(
        int opcode,
        uint left,
        uint right)
    {
        var order = opcode < 6
            ? ((int)left).CompareTo(value: (int)right)
            : left.CompareTo(value: right);

        return (opcode % 6) switch
        {
            0 => order == 0, 1 => order != 0, 2 => order > 0,
            3 => order >= 0, 4 => order < 0, var _ => order <= 0
        };
    }

    internal static uint Scalar(
        int opcode,
        uint left,
        uint right,
        ref bool scc)
    {
        switch (opcode)
        {
            case 0 or 4:

                var sum = (ulong)left
                    + right
                    + (opcode == 4 && scc
                        ? 1UL
                        : 0UL);

                scc = sum > uint.MaxValue;

                return unchecked((uint)sum);

            case 1 or 5:

                var subtrahend = right
                    + (opcode == 5 && scc
                        ? 1UL
                        : 0UL);

                scc = left < subtrahend;

                return unchecked((uint)(left - subtrahend));

            case 3:

                var difference = (long)(int)left - (int)right;
                scc = difference is < int.MinValue or > int.MaxValue;

                return unchecked((uint)difference);

            case 0xa:

                return scc
                    ? left
                    : right;

            case 0x26:

                return unchecked(left * right); // S_MUL_I32 does not modify SCC.
        }

        var result = opcode switch
        {
            0x10 => left | right, 0x12 => left ^ right, 0x14 => left & ~right,
            0x16 => left | ~right, 0x18 => ~(left & right), 0x1a => ~(left | right),
            0x1c => ~(left ^ right), 0x20 => left >> (int)(right & 31),
            0x22 => unchecked((uint)((int)left >> (int)(right & 31))),
            0x27 => Extract(
                value: left,
                control: right,
                signed: false),
            0x28 => Extract(
                value: left,
                control: right,
                signed: true),
            var _ => throw new InvalidDataException(message: "Unsupported scalar ALU operation.")
        };

        scc = result != 0;

        return result;
    }

    private static uint Extract(
        uint value,
        uint control,
        bool signed)
    {
        var offset = (int)(control & 31);
        var width = (int)((control >> 16) & 127);

        if (width == 0)
        {
            return 0;
        }

        if (width >= 32 - offset)
        {
            return signed
                ? unchecked((uint)((int)value >> offset))
                : value >> offset;
        }

        var result = (value >> offset) & ((1U << width) - 1);

        return signed && (result & (1U << (width - 1))) != 0
            ? result | (uint.MaxValue << width)
            : result;
    }

    internal static uint ReverseBits(
        uint value)
    {
        value = ((value & 0x55555555U) << 1) | ((value >> 1) & 0x55555555U);
        value = ((value & 0x33333333U) << 2) | ((value >> 2) & 0x33333333U);
        value = ((value & 0x0F0F0F0FU) << 4) | ((value >> 4) & 0x0F0F0F0FU);
        value = ((value & 0x00FF00FFU) << 8) | ((value >> 8) & 0x00FF00FFU);

        return (value << 16) | (value >> 16);
    }

    internal static uint Vector(
        Gfx10Instruction instruction,
        uint left,
        uint right,
        uint third)
    {
        return (instruction.Encoding, instruction.Opcode) switch
        {
            (Gfx10Encoding.Vop2, 0x16) => right >> (int)(left & 31),
            (Gfx10Encoding.Vop2, 0x1c) => left | right,
            (Gfx10Encoding.Vop2, 0x1d) => left ^ right,
            (Gfx10Encoding.Vop3, 0x346) => unchecked((left << (int)(right & 31)) + third),
            (Gfx10Encoding.Vop3, 0x347) => unchecked((left + right) << (int)(third & 31)),
            (Gfx10Encoding.Vop3, 0x36f) => (left << (int)(right & 31)) | third,
            var _ => throw new InvalidDataException(message: "Unsupported vector ALU operation.")
        };
    }
}
