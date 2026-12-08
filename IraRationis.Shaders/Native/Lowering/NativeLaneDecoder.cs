using IraRationis.Shaders.Native.Semantics;

namespace IraRationis.Shaders.Native.Lowering;

/// <summary>Closed integer semantic subset for a proven full-EXEC lane. No stage or memory ABI is inferred.</summary>
internal static class NativeLaneDecoder
{
    internal const int ScalarCount = 102;
    internal const int Scc = 102;
    internal const int VectorBase = 103;
    internal const int ExportBase = VectorBase + 256;

    internal static LaneInstruction Decode(Gfx10Instruction instruction, int vgprs, int[] outputs)
    {
        var word = instruction.Word0;
        var opcode = instruction.Opcode;
        var destination = (int)((word >> 16) & 127u);
        if (instruction.Encoding == Gfx10Encoding.Sopp)
        {
            return (opcode, instruction.Flow) switch
            {
                (0, Gfx10Flow.Next) => new(LaneOperation.NoOperation, opcode, default, [], []),
                (1, Gfx10Flow.End) => new(LaneOperation.End, opcode, default, OutputOperands(outputs), []),
                (2, Gfx10Flow.Jump) => new(LaneOperation.Jump, opcode, default, [], []),
                (4 or 5, Gfx10Flow.Conditional) => new(LaneOperation.Conditional, opcode, default, [LaneOperand.Read(Scc)], []),
                _ => throw Refuse(instruction)
            };
        }
        if (instruction.Flow != Gfx10Flow.Next)
        {
            throw Refuse(instruction);
        }
        if (VectorIntegerInstruction.TryDecode(instruction, vgprs, out var vector))
        {
            var operands = new LaneOperand[vector.Arity];
            operands[0] = Convert(vector.First);
            if (vector.Arity > 1)
            {
                operands[1] = Convert(vector.Second);
            }
            if (vector.Arity > 2)
            {
                operands[2] = Convert(vector.Third);
            }
            return new LaneInstruction(LaneOperation.Vector, opcode, vector.Operation, operands, [VectorBase + vector.Destination]);
        }
        if (NativeFloatLaneInstruction.TryDecode(instruction, vgprs, out var floating))
        {
            return floating;
        }
        if (instruction.Encoding == Gfx10Encoding.Sopc && opcode is >= 0 and <= 11)
        {
            return new LaneInstruction(LaneOperation.Compare, opcode, default,
                [Scalar(word & 255, instruction), Scalar((word >> 8) & 255, instruction)], [Scc]);
        }
        if (destination >= ScalarCount)
        {
            throw Refuse(instruction);
        }
        if (instruction.Encoding == Gfx10Encoding.Sopk && opcode == 0 && instruction.Bytes == 4)
        {
            return new LaneInstruction(LaneOperation.Move, opcode, default, [LaneOperand.Immediate(unchecked((uint)(short)word))], [destination]);
        }
        if (instruction.Encoding == Gfx10Encoding.Sop1 && opcode is 3 or 7)
        {
            var operand = Scalar(word & 255, instruction);
            return opcode == 3
                ? new LaneInstruction(LaneOperation.Move, opcode, default, [operand], [destination])
                : new LaneInstruction(LaneOperation.Scalar, 0x100, default, [operand], [destination, Scc]);
        }
        if (instruction.Encoding == Gfx10Encoding.Sop2 && opcode is 0 or 1 or 2 or 3 or 4 or 5 or 6 or 7 or 8 or 9 or 0xa
            or 0xe or 0x10 or 0x12 or 0x14 or 0x16 or 0x18 or 0x1a or 0x1c or 0x1e or 0x20 or 0x22 or 0x26)
        {
            var left = Scalar(word & 255, instruction);
            var right = Scalar((word >> 8) & 255, instruction);
            var reads = opcode is 4 or 5 or 0xa
                ? new[] { left, right, LaneOperand.Read(Scc) }
                : new[] { left, right };
            var writes = opcode is 0xa or 0x26 ? new[] { destination } : new[] { destination, Scc };
            return new LaneInstruction(LaneOperation.Scalar, opcode, default, reads, writes);
        }
        throw Refuse(instruction);
    }

    private static LaneOperand Scalar(uint selector, Gfx10Instruction instruction)
    {
        return selector switch
        {
            < ScalarCount => LaneOperand.Read((int)selector),
            >= 128 and <= 192 => LaneOperand.Immediate(selector - 128),
            >= 193 and <= 208 => LaneOperand.Immediate(unchecked(192u - selector)),
            255 when instruction.Bytes == 8 => LaneOperand.Immediate(instruction.Word1),
            _ => throw Refuse(instruction)
        };
    }

    private static LaneOperand Convert(IntegerVectorOperand operand)
    {
        return operand.Kind switch
        {
            IntegerVectorOperandKind.Constant => LaneOperand.Immediate(operand.Value),
            IntegerVectorOperandKind.ScalarRegister when operand.Value < ScalarCount => LaneOperand.Read((int)operand.Value),
            IntegerVectorOperandKind.VectorRegister => LaneOperand.Read(VectorBase + checked((int)operand.Value)),
            _ => throw new InvalidDataException("Unbound vector operand.")
        };
    }

    private static LaneOperand[] OutputOperands(int[] registers)
    {
        var result = new LaneOperand[registers.Length];
        for (var index = 0; index < result.Length; index++)
        {
            result[index] = LaneOperand.Read(registers[index]);
        }
        return result;
    }

    private static NotSupportedException Refuse(Gfx10Instruction instruction)
    {
        return new NotSupportedException($"Full EXEC integer lowering refuses {instruction.Encoding}:0x{instruction.Opcode:X} at 0x{instruction.Offset:X}.");
    }
}
