// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using IraRationis.Shaders.Native.Semantics;
using static IraRationis.Shaders.Native.Constants.Gfx10IntegerVectorEncodingConstants;
using static IraRationis.Shaders.Native.Constants.Gfx10IntegerVectorOpcodeConstants;

namespace IraRationis.Shaders.Raster;

public static partial class NativeStraightLinePixelCompiler
{
    internal static void VerifyPixelIntegerContracts()
    {
        const uint vectorSource = VectorRegisterSelectorBase;
        const int destination = 1;

        var word = Vop1Encoding
            | ((uint)Vop1NotOpcode << Vop1OpcodeShift)
            | ((uint)destination << Vop12DestinationShift)
            | vectorSource;

        Span<byte> code = stackalloc byte[ShortInstructionBytes];

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: code,
            value: word);

        var pc = ShortInstructionBytes;

        if (!TryReadPixelInteger(
                code: code,
                offset: 0,
                word: word,
                pc: ref pc,
                registerCount: 3,
                forward: false,
                operation: out var operation)
            || operation.Operation != IntegerVectorOperation.Not
            || operation.Destination != destination
            || pc != ShortInstructionBytes)
        {
            throw new InvalidOperationException(message: "Typed pixel integer decode failed.");
        }

        Span<int> registers = stackalloc int[3];
        registers.Fill(value: -1);
        registers[index: 0] = 7;

        var expression = LowerPixelInteger(
            registers: registers,
            operation: operation,
            word: word);

        if (expression
            != VectorIntegerInstruction.HlslExpression(
                operation: IntegerVectorOperation.Not,
                a: "r7"))
        {
            throw new InvalidOperationException(message: "Typed pixel integer lowering differs from shared semantics.");
        }

        registers[index: 0] = -1;
        var refused = false;

        try
        {
            _ = LowerPixelInteger(
                registers: registers,
                operation: operation,
                word: word);
        }
        catch (NotSupportedException)
        {
            refused = true;
        }

        if (!refused)
        {
            throw new InvalidOperationException(message: "Typed pixel lowering read an undefined VGPR.");
        }

        var state = new ForwardPixelState(count: 3);

        state.Write(
            register: 0,
            expression: "1u");

        var forward = LowerForwardInteger(
            state: state,
            operation: operation);

        if (forward
            != VectorIntegerInstruction.HlslExpression(
                operation: IntegerVectorOperation.Not,
                a: "r0"))
        {
            throw new InvalidOperationException(message: "Forward pixel integer lowering differs.");
        }
    }
}
