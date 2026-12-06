// /*
//  * @file TypedComputeProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\TypedComputeProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.Shaders.Compute.Models;

namespace IraRationis.Shaders.Compute;

/// <summary>Original, title-independent compute fixture and independent expected results.</summary>
public static class TypedComputeProbe
{
    private const int Budget = 32;

    public static TypedComputeProgram CreateProgram()
    {
        ComputeValueKind[] registers =
        [
            ComputeValueKind.UInt32, ComputeValueKind.UInt32, ComputeValueKind.UInt32,
            ComputeValueKind.UInt32, ComputeValueKind.UInt32, ComputeValueKind.Float32,
            ComputeValueKind.Float32, ComputeValueKind.Float32, ComputeValueKind.UInt32,
            ComputeValueKind.UInt32, ComputeValueKind.UInt32, ComputeValueKind.UInt32
        ];

        ComputeBlock[] blocks =
        [
            new(
                Instructions:
                [
                    new ComputeInstruction(
                        Operation: ComputeOperation.Constant,
                        Destination: 1,
                        Literal: new ComputeVector(
                            X: 1,
                            Y: 2,
                            Z: 3,
                            W: 4)),
                    new ComputeInstruction(
                        Operation: ComputeOperation.Constant,
                        Destination: 6,
                        Literal: FloatVector(
                            coordinateX: 2,
                            coordinateY: 2,
                            coordinateZ: 0.5f,
                            coordinateW: 4)),
                    new ComputeInstruction(
                        Operation: ComputeOperation.Constant,
                        Destination: 10,
                        Literal: new ComputeVector(
                            X: 255,
                            Y: 255,
                            Z: 255,
                            W: 255))
                ],
                Terminator: new ComputeTerminator(
                    Transfer: ComputeTransfer.Jump,
                    Target: 1)),
            new(
                Instructions:
                [
                    new ComputeInstruction(
                        Operation: ComputeOperation.LessThan,
                        Destination: 3,
                        Left: 0,
                        Right: 2)
                ],
                Terminator: new ComputeTerminator(
                    Transfer: ComputeTransfer.Branch,
                    Target: 2,
                    Alternative: 3,
                    Condition: 3)),
            new(
                Instructions:
                [
                    new ComputeInstruction(
                        Operation: ComputeOperation.Add,
                        Destination: 0,
                        Left: 0,
                        Right: 1)
                ],
                Terminator: new ComputeTerminator(
                    Transfer: ComputeTransfer.Jump,
                    Target: 1)),
            new(
                Instructions:
                [
                    new ComputeInstruction(
                        Operation: ComputeOperation.Multiply,
                        Destination: 7,
                        Left: 5,
                        Right: 6),
                    new ComputeInstruction(
                        Operation: ComputeOperation.Add,
                        Destination: 7,
                        Left: 7,
                        Right: 5),
                    new ComputeInstruction(
                        Operation: ComputeOperation.Subtract,
                        Destination: 7,
                        Left: 7,
                        Right: 5),
                    new ComputeInstruction(
                        Operation: ComputeOperation.LessThan,
                        Destination: 3,
                        Left: 5,
                        Right: 6),
                    new ComputeInstruction(
                        Operation: ComputeOperation.Select,
                        Destination: 7,
                        Left: 7,
                        Right: 5,
                        Mask: 3),
                    new ComputeInstruction(
                        Operation: ComputeOperation.Swizzle,
                        Destination: 7,
                        Left: 7,
                        Literal: new ComputeVector(
                            X: 3,
                            Y: 2,
                            Z: 1,
                            W: 0)),
                    new ComputeInstruction(
                        Operation: ComputeOperation.Bitcast,
                        Destination: 8,
                        Left: 7),
                    new ComputeInstruction(
                        Operation: ComputeOperation.Bitcast,
                        Destination: 7,
                        Left: 8),
                    new ComputeInstruction(
                        Operation: ComputeOperation.Multiply,
                        Destination: 9,
                        Left: 0,
                        Right: 1),
                    new ComputeInstruction(
                        Operation: ComputeOperation.Subtract,
                        Destination: 9,
                        Left: 9,
                        Right: 1),
                    new ComputeInstruction(
                        Operation: ComputeOperation.And,
                        Destination: 9,
                        Left: 9,
                        Right: 10),
                    new ComputeInstruction(
                        Operation: ComputeOperation.Constant,
                        Destination: 4,
                        Literal: new ComputeVector(
                            X: 256,
                            Y: 256,
                            Z: 256,
                            W: 256)),
                    new ComputeInstruction(
                        Operation: ComputeOperation.Or,
                        Destination: 9,
                        Left: 9,
                        Right: 4),
                    new ComputeInstruction(
                        Operation: ComputeOperation.Xor,
                        Destination: 9,
                        Left: 9,
                        Right: 4),
                    new ComputeInstruction(
                        Operation: ComputeOperation.Equal,
                        Destination: 11,
                        Left: 8,
                        Right: 8),
                    new ComputeInstruction(
                        Operation: ComputeOperation.Copy,
                        Destination: 4,
                        Left: 11)
                ],
                Terminator: new ComputeTerminator(Transfer: ComputeTransfer.Return))
        ];

        return new TypedComputeProgram(
            registers: registers,
            blocks: blocks,
            inputs: [2, 5],
            outputs: [0, 7, 8, 9, 3, 4],
            blockBudget: Budget);
    }

    public static uint[] CreateInput(
        uint iterations)
    {
        var input = new uint[TypedComputeProgram.StateWords];

        input[0] = iterations;
        input[1] = iterations;
        input[2] = iterations;
        input[3] = iterations;

        WriteVector(
            output: input,
            offset: 4,
            value: FloatVector(
                coordinateX: 1,
                coordinateY: 4,
                coordinateZ: 0.25f,
                coordinateW: 2));

        return input;
    }

    public static uint[] Expected(
        uint iterations)
    {
        var output = new uint[TypedComputeProgram.StateWords];

        // Entry + two blocks per iteration + final condition + return.
        if (iterations > (Budget - 3) / 2)
        {
            return output;
        }

        var floats = FloatVector(
            coordinateX: 8,
            coordinateY: 0.125f,
            coordinateZ: 4,
            coordinateW: 2);

        WriteVector(
            output: output,
            offset: 0,
            value: new ComputeVector(
                X: iterations,
                Y: 2 * iterations,
                Z: 3 * iterations,
                W: 4 * iterations));

        WriteVector(
            output: output,
            offset: 4,
            value: floats);

        WriteVector(
            output: output,
            offset: 8,
            value: floats);

        WriteVector(
            output: output,
            offset: 12,
            value: new ComputeVector(
                X: unchecked(iterations - 1) & 255,
                Y: unchecked(4 * iterations - 2) & 255,
                Z: unchecked(9 * iterations - 3) & 255,
                W: unchecked(16 * iterations - 4) & 255));

        WriteVector(
            output: output,
            offset: 16,
            value: new ComputeVector(
                X: 1,
                Y: 0,
                Z: 1,
                W: 1));

        WriteVector(
            output: output,
            offset: 20,
            value: new ComputeVector(
                X: 1,
                Y: 1,
                Z: 1,
                W: 1));

        output[TypedComputeProgram.StatusWord] = 1;

        return output;
    }

    public static void Verify(
        TypedComputeProgram program)
    {
        for (var index = 0u; index < 64; index++)
        {
            var iterations = index == 63
                ? uint.MaxValue
                : index;

            var expected = Expected(iterations: iterations);

            if (!program
                    .Evaluate(input: CreateInput(iterations: iterations))
                    .AsSpan()
                    .SequenceEqual(other: expected))
            {
                throw new InvalidOperationException(
                    message: $"Typed compute CPU mismatch at iteration count {iterations}.");
            }
        }

        ComputeValueKind[] kinds = [ComputeValueKind.UInt32, ComputeValueKind.Float32];
        var end = new ComputeTerminator(Transfer: ComputeTransfer.Return);

        var valid = new ComputeBlock(
            Instructions: [],
            Terminator: end);

        Reject(
            action: () => new TypedComputeProgram(
                registers: kinds,
                blocks:
                [
                    new ComputeBlock(
                        Instructions: [],
                        Terminator: new ComputeTerminator(
                            Transfer: ComputeTransfer.Jump,
                            Target: 1))
                ],
                inputs: [],
                outputs: [],
                blockBudget: 1));

        Reject(
            action: () => new TypedComputeProgram(
                registers: kinds,
                blocks: [valid, valid],
                inputs: [],
                outputs: [],
                blockBudget: 1));

        Reject(
            action: () => new TypedComputeProgram(
                registers: kinds,
                blocks: [valid],
                inputs: [0, 0],
                outputs: [],
                blockBudget: 1));

        Reject(
            action: () => new TypedComputeProgram(
                registers: kinds,
                blocks: [valid],
                inputs: [],
                outputs: [2],
                blockBudget: 1));

        Reject(
            action: () => new TypedComputeProgram(
                registers: kinds,
                blocks: [valid],
                inputs: [],
                outputs: [],
                blockBudget: 0));

        Reject(
            action: () => new TypedComputeProgram(
                registers: kinds,
                blocks:
                [
                    new ComputeBlock(
                        Instructions:
                        [
                            new ComputeInstruction(
                                Operation: ComputeOperation.Add,
                                Destination: 0,
                                Left: 0,
                                Right: 1)
                        ],
                        Terminator: end)
                ],
                inputs: [],
                outputs: [],
                blockBudget: 1));

        Reject(
            action: () => new TypedComputeProgram(
                registers: kinds,
                blocks:
                [
                    new ComputeBlock(
                        Instructions:
                        [
                            new ComputeInstruction(
                                Operation: ComputeOperation.Swizzle,
                                Destination: 0,
                                Left: 0,
                                Literal: new ComputeVector(
                                    X: 0,
                                    Y: 1,
                                    Z: 2,
                                    W: 4))
                        ],
                        Terminator: end)
                ],
                inputs: [],
                outputs: [],
                blockBudget: 1));

        Reject(
            action: () => new TypedComputeProgram(
                registers: kinds,
                blocks:
                [
                    new ComputeBlock(
                        Instructions: [],
                        Terminator: new ComputeTerminator(
                            Transfer: ComputeTransfer.Branch,
                            Target: 1,
                            Alternative: 1,
                            Condition: 1)),
                    valid
                ],
                inputs: [],
                outputs: [],
                blockBudget: 1));

        Reject(action: () => program.Evaluate(input: new uint[TypedComputeProgram.StateWords - 1]));

        Console.WriteLine(
            value:
            "[runtime] IRX-R66-CPU: states=64; blocks=4; vectorTypes=2; invalidCases=9; loopBudget=verified; branch=verified; reference=verified.");
    }

    private static void Reject(
        Action action)
    {
        try
        {
            action();
        }
        catch (ArgumentException)
        {
            return;
        }

        throw new InvalidOperationException(message: "Invalid typed compute program or input was accepted.");
    }

    private static ComputeVector FloatVector(
        float coordinateX,
        float coordinateY,
        float coordinateZ,
        float coordinateW)
    {
        return new ComputeVector(
            X: BitConverter.SingleToUInt32Bits(value: coordinateX),
            Y: BitConverter.SingleToUInt32Bits(value: coordinateY),
            Z: BitConverter.SingleToUInt32Bits(value: coordinateZ),
            W: BitConverter.SingleToUInt32Bits(value: coordinateW));
    }

    private static void WriteVector(
        Span<uint> output,
        int offset,
        ComputeVector value)
    {
        output[index: offset] = value.X;
        output[index: offset + 1] = value.Y;
        output[index: offset + 2] = value.Z;
        output[index: offset + 3] = value.W;
    }
}
