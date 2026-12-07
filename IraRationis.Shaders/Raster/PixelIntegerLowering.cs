// SPDX-License-Identifier: GPL-3.0-or-later

using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Semantics;
using static IraRationis.Shaders.Native.Constants.Gfx10IntegerVectorEncodingConstants;
using static IraRationis.Shaders.Native.Constants.Gfx10IntegerVectorOpcodeConstants;

namespace IraRationis.Shaders.Raster;

public static partial class NativeStraightLinePixelCompiler
{
    private const uint Vop1EncodingMask = 0xFE000000U;

    private const uint Vop1Encoding = 0x7E000000U;

    private const uint Vop3EncodingMask = 0xFC000000U;

    private const uint Vop3Encoding = 0xD4000000U;

    private const uint Vop2EncodingMask = 0x80000000U;

    private const int Vop1OpcodeShift = 9;

    private const int Vop2OpcodeShift = 25;

    private const int Vop3OpcodeShift = 16;

    private const uint Vop3OpcodeMask = 0x3FFU;

    // Only stateless integer operations. Never admit an operation by opcode alone;
    // the shared decoder validates modifiers, widths, register extent and operands.
    private static bool TryReadPixelInteger(
        ReadOnlySpan<byte> code,
        int offset,
        uint word,
        ref int pc,
        int registerCount,
        bool forward,
        out VectorIntegerInstruction operation)
    {
        operation = default(VectorIntegerInstruction);
        Gfx10Encoding encoding;
        int opcode;

        if ((word & Vop1EncodingMask) == Vop1Encoding)
        {
            encoding = Gfx10Encoding.Vop1;
            opcode = (int)((word >> Vop1OpcodeShift) & VectorRegisterIndexMask);
        }
        else if ((word & Vop3EncodingMask) == Vop3Encoding)
        {
            encoding = Gfx10Encoding.Vop3;
            opcode = (int)((word >> Vop3OpcodeShift) & Vop3OpcodeMask);
        }
        else if ((word & Vop2EncodingMask) == NoModifiers)
        {
            encoding = Gfx10Encoding.Vop2;
            opcode = (int)(word >> Vop2OpcodeShift);
        }
        else
        {
            return false;
        }

        if (!VectorIntegerInstruction.TryGetOperation(
                encoding: encoding,
                opcode: opcode,
                operation: out var kind,
                arity: out var arity)
            || kind == IntegerVectorOperation.Move
            || (!forward && encoding == Gfx10Encoding.Vop2 && kind == IntegerVectorOperation.Add)
            || (encoding == Gfx10Encoding.Vop3 && opcode == Vop3MultiplyLowOpcodeLegacyAlias))
        {
            // Preserve existing move/packed-value behavior and the legacy refusal.
            return false;
        }

        var wide = encoding == Gfx10Encoding.Vop3;
        var extended = wide || (word & OperandSelectorMask) == LiteralOperandSelector;

        var word1 = extended
            ? Take(
                code: code,
                pc: ref pc)
            : NoModifiers;

        if (wide
            && arity == IntegerVectorOperationInfo.BinaryArity
            && ((word1 >> ThirdOperandShift) & OperandSelectorMask) != NoModifiers)
        {
            throw Refuse(
                offset: offset,
                word: word,
                reason: "unused VOP3 source field");
        }

        var native = new Gfx10Instruction(
            Offset: offset,
            Bytes: extended
                ? ExtendedInstructionBytes
                : ShortInstructionBytes,
            Encoding: encoding,
            Opcode: opcode,
            Word0: word,
            Word1: word1,
            Flow: Gfx10Flow.Next,
            Target: -1);

        if (!VectorIntegerInstruction.TryDecode(
                native: native,
                vgprs: registerCount,
                instruction: out operation))
        {
            throw Refuse(
                offset: offset,
                word: word,
                reason: "integer operand or modifier not admitted");
        }

        return true;
    }

    private static string PixelIntegerOperand(
        ReadOnlySpan<int> registers,
        IntegerVectorOperand operand,
        int offset,
        uint word)
    {
        return operand.Kind switch
        {
            IntegerVectorOperandKind.VectorRegister => ReadRegister(
                registers: registers,
                register: (int)operand.Value,
                offset: offset,
                word: word),
            IntegerVectorOperandKind.Constant => $"0x{operand.Value:X8}u",
            var _ => throw Refuse(
                offset: offset,
                word: word,
                reason: "unbound scalar operand")
        };
    }

    private static string LowerPixelInteger(
        ReadOnlySpan<int> registers,
        VectorIntegerInstruction operation,
        uint word)
    {
        var first = PixelIntegerOperand(
            registers: registers,
            operand: operation.First,
            offset: operation.Offset,
            word: word);

        var second = operation.Arity >= IntegerVectorOperationInfo.BinaryArity
            ? PixelIntegerOperand(
                registers: registers,
                operand: operation.Second,
                offset: operation.Offset,
                word: word)
            : VectorIntegerHlslEmitter.ZeroLiteral;

        var third = operation.Arity == IntegerVectorOperationInfo.TernaryArity
            ? PixelIntegerOperand(
                registers: registers,
                operand: operation.Third,
                offset: operation.Offset,
                word: word)
            : VectorIntegerHlslEmitter.ZeroLiteral;

        return VectorIntegerInstruction.HlslExpression(
            operation: operation.Operation,
            a: first,
            b: second,
            c: third);
    }

    private static string LowerForwardInteger(
        ForwardPixelState state,
        VectorIntegerInstruction operation)
    {
        string Resolve(
            IntegerVectorOperand operand)
        {
            return operand.Kind switch
            {
                IntegerVectorOperandKind.VectorRegister => state.Read(register: (int)operand.Value),
                IntegerVectorOperandKind.ScalarRegister => state.Operand(
                    selector: (int)operand.Value,
                    literal: NoModifiers),
                IntegerVectorOperandKind.Constant => $"0x{operand.Value:X8}u",
                var _ => throw new NotSupportedException(message: "Unknown typed pixel operand.")
            };
        }

        var first = Resolve(operand: operation.First);

        var second = operation.Arity >= IntegerVectorOperationInfo.BinaryArity
            ? Resolve(operand: operation.Second)
            : VectorIntegerHlslEmitter.ZeroLiteral;

        var third = operation.Arity == IntegerVectorOperationInfo.TernaryArity
            ? Resolve(operand: operation.Third)
            : VectorIntegerHlslEmitter.ZeroLiteral;

        return VectorIntegerInstruction.HlslExpression(
            operation: operation.Operation,
            a: first,
            b: second,
            c: third);
    }
}
