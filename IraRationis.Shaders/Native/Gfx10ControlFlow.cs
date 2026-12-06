// /*
//  * @file Gfx10ControlFlow.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Native\Gfx10ControlFlow.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using IraRationis.Shaders.Diagnostics;

namespace IraRationis.Shaders.Native;

public static class Gfx10ControlFlow
{
    public const int DecoderVersion = 4;

    private const int MaxCodeBytes = 16 * 1024 * 1024;

    private const int MaxInstructions = 262144;

    public static Gfx10Instruction[] Decode(
        ReadOnlySpan<byte> code)
    {
        using var operation = ShaderWork.Begin(
            operation: "RDNA2-decode/CFG",
            identity: string.Empty,
            profile: string.Empty,
            workload: code.Length);

        var result = DecodeCore(code: code);
        operation?.Complete();

        return result;
    }

    private static Gfx10Instruction[] DecodeCore(
        ReadOnlySpan<byte> code)
    {
        if (code.IsEmpty || code.Length > MaxCodeBytes || (code.Length & 3) != 0)
        {
            throw new InvalidDataException(message: "GFX10: invalid executable extent");
        }

        // 0 = unknown; 1 = instruction start; 2 = continuation. Branches cannot target a continuation.
        var occupancy = new byte[code.Length / 4];
        var instructions = new List<Gfx10Instruction>();
        var byEnd = new Dictionary<int, Gfx10Instruction>();
        var protectedEntries = new HashSet<int>();
        var targets = new Stack<int>();
        targets.Push(item: 0);

        while (targets.TryPop(result: out var pc))
        {
            while (true)
            {
                if (pc < 0 || pc >= code.Length || (pc & 3) != 0)
                {
                    throw new InvalidDataException(message: $"GFX10: target outside executable at 0x{pc:X}");
                }

                var state = occupancy[pc / 4];

                if (state == 1)
                {
                    break;
                }

                if (state != 0)
                {
                    throw new InvalidDataException(message: $"GFX10: branch into instruction at 0x{pc:X}");
                }

                if (instructions.Count == MaxInstructions)
                {
                    throw new NotSupportedException(message: "GFX10: instruction budget exceeded");
                }

                var instruction = Read(
                    code: code,
                    offset: pc);

                if (instruction.Flow == Gfx10Flow.Indirect)
                {
                    if (!TryResolvePcRelativeJump(
                            jump: instruction,
                            byEnd: byEnd,
                            codeBytes: code.Length,
                            protectedEntries: protectedEntries,
                            target: out var target))
                    {
                        throw Unsupported(
                            encoding: instruction.Encoding,
                            opcode: instruction.Opcode,
                            offset: pc,
                            reason: "indirect control flow");
                    }

                    instruction = instruction with { Flow = Gfx10Flow.Jump, Target = target };
                }

                for (var i = 0; i < instruction.Bytes / 4; i++)
                {
                    if (occupancy[pc / 4 + i] != 0)
                    {
                        throw new InvalidDataException(message: $"GFX10: overlapping instructions at 0x{pc:X}");
                    }

                    occupancy[pc / 4 + i] = i == 0
                        ? (byte)1
                        : (byte)2;
                }

                instructions.Add(item: instruction);

                byEnd.Add(
                    key: instruction.Next,
                    value: instruction);

                if (instruction.Flow == Gfx10Flow.End)
                {
                    break;
                }

                if (instruction.Flow == Gfx10Flow.Jump)
                {
                    pc = instruction.Target;

                    continue;
                }

                if (instruction.Flow == Gfx10Flow.Conditional)
                {
                    targets.Push(item: instruction.Target);
                }

                pc = instruction.Next;
            }
        }

        // An alternative incoming edge could bypass part of the PC construction. Reject even
        // when that edge is discovered after the indirect jump itself.
        foreach (var instruction in instructions)
        {
            if (instruction.Flow is Gfx10Flow.Jump or Gfx10Flow.Conditional
                && protectedEntries.Contains(item: instruction.Target))
            {
                throw new NotSupportedException(
                    message: $"GFX10: alternate entry into PC construction at 0x{instruction.Target:X}");
            }
        }

        instructions.Sort(comparison: static (a, b) => a.Offset.CompareTo(value: b.Offset));

        return instructions.ToArray();
    }

    // Only use with the sorted output of Decode. The decoder already proved that
    // the adjacent arithmetic defines the SETPC target and excluded alternate entries.
    // Shared by CPU and shader-reference backends; constant work per instruction.
    internal static bool IsProvenPcRead(
        ReadOnlySpan<Gfx10Instruction> instructions,
        int index)
    {
        if ((uint)index >= (uint)instructions.Length || instructions.Length - index < 4)
        {
            return false;
        }

        var read = instructions[index: index];
        var low = instructions[index: index + 1];
        var high = instructions[index: index + 2];
        var jump = instructions[index: index + 3];

        return read is { Encoding: Gfx10Encoding.Sop1, Opcode: 0x1f }
            && jump is { Encoding: Gfx10Encoding.Sop1, Opcode: 0x20, Flow: Gfx10Flow.Jump }
            && ((read.Word0 >> 16) & 127U) == (jump.Word0 & 255U)
            && read.Next == low.Offset
            && low.Next == high.Offset
            && high.Next == jump.Offset;
    }

    public static int CountBlocks(
        ReadOnlySpan<Gfx10Instruction> instructions)
    {
        if (instructions.IsEmpty)
        {
            return 0;
        }

        var leaders = new HashSet<int> { instructions[index: 0].Offset };

        foreach (var instruction in instructions)
        {
            if (instruction.Flow is Gfx10Flow.Jump or Gfx10Flow.Conditional)
            {
                leaders.Add(item: instruction.Target);
            }

            if (instruction.Flow == Gfx10Flow.Conditional)
            {
                leaders.Add(item: instruction.Next);
            }
        }

        // Disjoint reachable code after a terminating edge begins a new block.
        for (var i = 1; i < instructions.Length; i++)
        {
            var prior = instructions[index: i - 1];

            if (prior.Next != instructions[index: i].Offset || prior.Flow != Gfx10Flow.Next)
            {
                leaders.Add(item: instructions[index: i].Offset);
            }
        }

        return leaders.Count;
    }

    private static Gfx10Instruction Read(
        ReadOnlySpan<byte> code,
        int offset)
    {
        var w = ReadWord(
            code: code,
            offset: offset);

        var encoding = Gfx10Encoding.Sopp;
        var op = 0;
        var dwords = 1;
        uint second = 0;
        var flow = Gfx10Flow.Next;

        if ((w & 0x80000000U) == 0)
        {
            var src = w & 511;

            dwords += src is 0xff or 0xf9 or 0xfa or 0xe9 or 0xea
                ? 1
                : 0;

            var top = w >> 25;

            if (top == 0x3f)
            {
                encoding = Gfx10Encoding.Vop1;
                op = (int)((w >> 9) & 255);
            }
            else if (top == 0x3e)
            {
                encoding = Gfx10Encoding.Vopc;
                op = (int)((w >> 17) & 255);
            }
            else
            {
                encoding = Gfx10Encoding.Vop2;
                op = (int)top;

                if (op is 0x20 or 0x21 or 0x2c or 0x2d or 0x37 or 0x38)
                {
                    dwords = 2;
                }
            }
        }
        else if (w >> 30 == 2)
        {
            var tag = w >> 23;

            if (tag == 0x17d)
            {
                encoding = Gfx10Encoding.Sop1;
                op = (int)((w >> 8) & 255);

                dwords += (w & 255) == 255
                    ? 1
                    : 0;

                if (op is 0x20 or 0x21 or 0x22)
                {
                    flow = Gfx10Flow.Indirect;
                }
            }
            else if (tag == 0x17e)
            {
                encoding = Gfx10Encoding.Sopc;
                op = (int)((w >> 16) & 127);

                dwords += (w & 255) == 255 || ((w >> 8) & 255) == 255
                    ? 1
                    : 0;
            }
            else if (tag == 0x17f)
            {
                encoding = Gfx10Encoding.Sopp;
                op = (int)((w >> 16) & 127);

                flow = op switch
                {
                    1 or 0x1b or 0x1e or 0x1f => Gfx10Flow.End,
                    2 => Gfx10Flow.Jump,
                    >= 4 and <= 9 or >= 0x17 and <= 0x1a => Gfx10Flow.Conditional,
                    0 or 3 or >= 0xa and <= 0x16 or >= 0x20 and <= 0x25 or 0x28 => Gfx10Flow.Next,
                    var _ => throw Unsupported(
                        encoding: encoding,
                        opcode: op,
                        offset: offset,
                        reason: "unclassified control opcode")
                };

                if (op is 0x11 or 0x12)
                {
                    throw Unsupported(
                        encoding: encoding,
                        opcode: op,
                        offset: offset,
                        reason: "trap or halt control");
                }
            }
            else if (w >> 28 == 0xb)
            {
                encoding = Gfx10Encoding.Sopk;
                op = (int)((w >> 23) & 31);

                dwords += op == 0x15
                    ? 1
                    : 0;

                if (op is 0x16 or 0x1b or 0x1c)
                {
                    throw Unsupported(
                        encoding: encoding,
                        opcode: op,
                        offset: offset,
                        reason: "call or subvector control flow");
                }
            }
            else
            {
                encoding = Gfx10Encoding.Sop2;
                op = (int)((w >> 23) & 127);

                dwords += (w & 255) == 255 || ((w >> 8) & 255) == 255
                    ? 1
                    : 0;
            }
        }
        else
        {
            var group = w >> 26;
            dwords = 2;

            switch (group)
            {
                case 0x32:

                    encoding = Gfx10Encoding.Vintrp;
                    op = (int)((w >> 16) & 3);
                    dwords = 1;

                    break;

                case 0x33:
                case 0x35:

                    encoding = group == 0x33
                        ? Gfx10Encoding.Vop3P
                        : Gfx10Encoding.Vop3;

                    op = (int)((w >> 16)
                        & (group == 0x33
                            ? 127U
                            : 1023U));

                    second = ReadWord(
                        code: code,
                        offset: offset + 4);

                    if ((second & 511) == 255 || ((second >> 9) & 511) == 255 || ((second >> 18) & 511) == 255)
                    {
                        dwords++;
                    }

                    break;

                case 0x36:

                    encoding = Gfx10Encoding.Ds;
                    op = (int)((w >> 18) & 255);

                    break;

                case 0x37:

                    encoding = ((w >> 14) & 3) switch
                    {
                        0 => Gfx10Encoding.Flat, 1 => Gfx10Encoding.Scratch, 2 => Gfx10Encoding.Global,
                        var _ => throw new InvalidDataException(
                            message: $"GFX10: reserved FLAT segment at 0x{offset:X}")
                    };

                    op = (int)((w >> 18) & 127);

                    break;

                case 0x38:

                    encoding = Gfx10Encoding.Mubuf;
                    op = (int)(((w >> 18) & 127) | (((w >> 25) & 1) << 7));

                    break;

                case 0x3a:

                    encoding = Gfx10Encoding.Mtbuf;

                    second = ReadWord(
                        code: code,
                        offset: offset + 4);

                    op = (int)(((w >> 16) & 7) | (((second >> 21) & 1) << 3));

                    break;

                case 0x3c:

                    encoding = Gfx10Encoding.Mimg;
                    op = (int)(((w >> 18) & 127) | ((w & 1) << 7));
                    dwords += (int)((w >> 1) & 3);

                    break;

                case 0x3d:

                    encoding = Gfx10Encoding.Smem;
                    op = (int)((w >> 18) & 255);

                    break;

                case 0x3e:

                    encoding = Gfx10Encoding.Exp;

                    break;

                default:

                    throw new NotSupportedException(message: $"GFX10: encoding 0x{group:X} at 0x{offset:X}");
            }
        }

        var bytes = dwords * 4;

        if (bytes > code.Length - offset)
        {
            throw new InvalidDataException(message: $"GFX10: truncated instruction at 0x{offset:X}");
        }

        if (dwords > 1)
        {
            second = ReadWord(
                code: code,
                offset: offset + 4);
        }

        var target = flow is Gfx10Flow.Conditional or Gfx10Flow.Jump
            ? checked(offset + bytes + unchecked((short)w) * 4)
            : -1;

        return new Gfx10Instruction(
            Offset: offset,
            Bytes: bytes,
            Encoding: encoding,
            Opcode: op,
            Word0: w,
            Word1: second,
            Flow: flow,
            Target: target);
    }

    // Prove a complete adjacent 64-bit add/carry or subtract/borrow. Both DWORDs may
    // use inline integer or literal constants; add operands may be commuted. The
    // resulting displacement must be small enough to remain inside this executable.
    // The proof is relocatable: no host or guest absolute address is assumed.
    private static bool TryResolvePcRelativeJump(
        Gfx10Instruction jump,
        IReadOnlyDictionary<int, Gfx10Instruction> byEnd,
        int codeBytes,
        HashSet<int> protectedEntries,
        out int target)
    {
        target = -1;
        var pair = jump.Word0 & 255U;

        if (jump.Encoding != Gfx10Encoding.Sop1
            || jump.Opcode != 0x20
            || jump.Bytes != 4
            || pair > 100
            || (pair & 1U) != 0
            || !byEnd.TryGetValue(
                key: jump.Offset,
                value: out var high)
            || !byEnd.TryGetValue(
                key: high.Offset,
                value: out var low)
            || !byEnd.TryGetValue(
                key: low.Offset,
                value: out var getpc)
            || getpc.Encoding != Gfx10Encoding.Sop1
            || getpc.Opcode != 0x1f
            || getpc.Bytes != 4
            || ((getpc.Word0 >> 16) & 127U) != pair
            || getpc.Flow != Gfx10Flow.Next)
        {
            return false;
        }

        var addition = low.Opcode == 0 && high.Opcode == 4;
        var subtraction = low.Opcode == 1 && high.Opcode == 5;

        if ((!addition && !subtraction)
            || !TryReadPcArithmeticConstant(
                instruction: low,
                register: pair,
                commutative: addition,
                constant: out var lowConstant)
            || !TryReadPcArithmeticConstant(
                instruction: high,
                register: pair + 1,
                commutative: addition,
                constant: out var highConstant))
        {
            return false;
        }

        var bits = ((ulong)highConstant << 32) | lowConstant;

        var delta = unchecked((long)(subtraction
            ? 0UL - bits
            : bits));

        if (delta < -codeBytes || delta > codeBytes)
        {
            return false;
        }

        var destination = getpc.Next + delta;

        if (destination < 0 || destination >= codeBytes || (destination & 3) != 0)
        {
            return false;
        }

        protectedEntries.Add(item: low.Offset);
        protectedEntries.Add(item: high.Offset);
        protectedEntries.Add(item: jump.Offset);
        target = (int)destination;

        return true;
    }

    private static bool TryReadPcArithmeticConstant(
        in Gfx10Instruction instruction,
        uint register,
        bool commutative,
        out uint constant)
    {
        constant = 0;

        if (instruction.Encoding != Gfx10Encoding.Sop2
            || instruction.Flow != Gfx10Flow.Next
            || ((instruction.Word0 >> 16) & 127U) != register)
        {
            return false;
        }

        var first = instruction.Word0 & 255U;
        var second = (instruction.Word0 >> 8) & 255U;

        var selector = first == register
            ? second
            : commutative && second == register
                ? first
                : 0U;

        if (selector == 255 && instruction.Bytes == 8)
        {
            constant = instruction.Word1;

            return true;
        }

        if (instruction.Bytes != 4)
        {
            return false;
        }

        if (selector is >= 128 and <= 192)
        {
            constant = selector - 128;

            return true;
        }

        if (selector is >= 193 and <= 208)
        {
            constant = unchecked(0U - (selector - 192));

            return true;
        }

        return false;
    }

    private static uint ReadWord(
        ReadOnlySpan<byte> code,
        int offset)
    {
        if (offset < 0 || offset > code.Length - 4)
        {
            throw new InvalidDataException(message: $"GFX10: missing DWORD at 0x{offset:X}");
        }

        return BinaryPrimitives.ReadUInt32LittleEndian(source: code[offset..]);
    }

    private static NotSupportedException Unsupported(
        Gfx10Encoding encoding,
        int opcode,
        int offset,
        string reason)
    {
        return new NotSupportedException(message: $"GFX10: {encoding}:0x{opcode:X} {reason} at 0x{offset:X}");
    }
}
