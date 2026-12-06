// /*
//  * @file WorkgroupFloatAlu.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\WorkgroupFloatAlu.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file WorkgroupFloatAlu.cs
 * @description Evaluates bounded binary32 vector operations for the CPU workgroup reference.
 * @author Damon William
 * @date 2026-12-05
 * @details The caller opts into round-to-nearest arithmetic over normal finite operands and signed zeros.
 */

namespace IraRationis.Shaders.Compute.Workgroups;

internal static class WorkgroupFloatAlu
{
    internal const int Add = 0x03;

    internal const int Subtract = 0x04;

    internal const int SubtractReverse = 0x05;

    internal const int MultiplyLegacy = 0x07;

    internal const int Multiply = 0x08;

    internal const int Minimum = 0x0F;

    internal const int Maximum = 0x10;

    internal const int FusedAccumulate = 0x2B;

    internal const int Reciprocal = 0x2A;

    internal const int SquareRoot = 0x33;

    private const uint SignMask = 0x80000000U;

    private const uint ExponentMask = 0x7F800000U;

    private const uint MagnitudeMask = 0x7FFFFFFFU;

    private const uint SmallestNormalMagnitude = 0x00800000U;

    internal static bool SupportsOpcode(
        int opcode)
    {
        return opcode is Add
            or Subtract
            or SubtractReverse
            or MultiplyLegacy
            or Multiply
            or Minimum
            or Maximum
            or FusedAccumulate;
    }

    internal static bool SupportsApproximateOpcode(
        int opcode)
    {
        return opcode is Reciprocal or SquareRoot;
    }

    // AMD specifies 1 ULP error for these VOP1 instructions. Compare a device result
    // with this rounded mathematical reference. Approximation can change control flow
    // near comparisons, so reference execution cannot establish bitwise culling parity.
    internal static uint EvaluateApproximation(
        int opcode,
        uint operandBits)
    {
        RequireFiniteNormalOrZero(bits: operandBits);

        var magnitude = operandBits & MagnitudeMask;
        var operand = BitConverter.UInt32BitsToSingle(value: operandBits);

        var result = opcode switch
        {
            Reciprocal when magnitude != 0 => 1.0f / operand,
            SquareRoot when magnitude == 0 => operand,
            SquareRoot when (operandBits & SignMask) == 0 => MathF.Sqrt(x: operand),
            var _ => throw new InvalidDataException(
                message: "FP32 reference reciprocal and square root require a supported finite domain.")
        };

        var resultBits = BitConverter.SingleToUInt32Bits(value: result);
        RequireFiniteNormalOrZero(bits: resultBits);

        // At the smallest normal result, one lower representable magnitude is subnormal.
        // Keep the reciprocal comparison away from the hardware's denormal flush boundary.
        if (opcode == Reciprocal && (resultBits & MagnitudeMask) <= SmallestNormalMagnitude)
        {
            throw new InvalidDataException(message: "FP32 reference reciprocal is too close to denormal flushing.");
        }

        return resultBits;
    }

    internal static uint Evaluate(
        int opcode,
        uint leftBits,
        uint rightBits,
        uint accumulatorBits)
    {
        RequireFiniteNormalOrZero(bits: leftBits);
        RequireFiniteNormalOrZero(bits: rightBits);

        var left = BitConverter.UInt32BitsToSingle(value: leftBits);
        var right = BitConverter.UInt32BitsToSingle(value: rightBits);
        var leftIsZero = (leftBits & MagnitudeMask) == 0;
        var rightIsZero = (rightBits & MagnitudeMask) == 0;

        switch (opcode)
        {
            case Minimum:

                if (leftIsZero && rightIsZero)
                {
                    return leftBits | rightBits;
                }

                return left < right
                    ? leftBits
                    : rightBits;

            case Maximum:

                if (leftIsZero && rightIsZero)
                {
                    return leftBits & rightBits;
                }

                return left > right
                    ? leftBits
                    : rightBits;

            case MultiplyLegacy when leftIsZero || rightIsZero:

                return 0;
        }

        if (opcode == FusedAccumulate)
        {
            RequireFiniteNormalOrZero(bits: accumulatorBits);
        }

        var value = opcode switch
        {
            Add => left + right,
            Subtract => left - right,
            SubtractReverse => right - left,
            Multiply or MultiplyLegacy => left * right,
            FusedAccumulate => MathF.FusedMultiplyAdd(
                x: left,
                y: right,
                z: BitConverter.UInt32BitsToSingle(value: accumulatorBits)),
            var _ => throw new InvalidDataException(message: "Unsupported reference FP32 opcode.")
        };

        var bits = BitConverter.SingleToUInt32Bits(value: value);
        RequireFiniteNormalOrZero(bits: bits);

        return bits;
    }

    private static void RequireFiniteNormalOrZero(
        uint bits)
    {
        var exponent = bits & ExponentMask;

        if (exponent == ExponentMask || (exponent == 0 && (bits & MagnitudeMask) != 0))
        {
            throw new InvalidDataException(
                message: "FP32 reference arithmetic requires normal finite values or signed zero.");
        }
    }
}
