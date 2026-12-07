namespace IraRationis.Shaders.Native.Semantics;

/// <summary>Authored CPU known-answer tests and HLSL emitter shape checks; not GPU execution tests.</summary>
internal static class VectorIntegerOperationContracts
{
    internal static void Verify()
    {
        const uint zero = IntegerWord32.Zero;
        const uint one = 1U;
        const uint two = 2U;
        const uint three = 3U;
        const uint four = 4U;
        const uint six = 6U;
        const uint seven = 7U;
        const uint eight = 8U;
        const uint ten = 10U;
        const uint twelve = 12U;
        const uint allBits = uint.MaxValue;
        const uint signBit = 0x80000000U;
        const uint negativeOne = allBits;
        const uint signExtendedHalf = 0xC0000000U;
        const uint shiftBeyondWord = IntegerWord32.BitWidth + one;
        const uint reverseInput = 0x01234567U;
        const uint reverseExpected = 0xE6A2C480U;
        const uint selectMask = 0xF0U;
        const uint selectTrue = 0xAAU;
        const uint selectFalse = 0x55U;
        const uint selectExpected = 0xA5U;

        // All currently admitted operation identities receive an independent expected value.
        ReadOnlySpan<(IntegerVectorOperation Operation, uint A, uint B, uint C, uint Expected, int Arity)> cases =
        [
            (IntegerVectorOperation.Move, seven, zero, zero, seven, IntegerVectorOperationInfo.UnaryArity),
            (IntegerVectorOperation.Add, allBits, one, zero, zero, IntegerVectorOperationInfo.BinaryArity),
            (IntegerVectorOperation.Subtract, zero, one, zero, allBits, IntegerVectorOperationInfo.BinaryArity),
            (IntegerVectorOperation.ReverseSubtract, one, zero, zero, allBits, IntegerVectorOperationInfo.BinaryArity),
            (IntegerVectorOperation.MultiplyLow, signBit, two, zero, zero, IntegerVectorOperationInfo.BinaryArity),
            (IntegerVectorOperation.SignedMin, negativeOne, one, zero, negativeOne,
                IntegerVectorOperationInfo.BinaryArity),
            (IntegerVectorOperation.SignedMax, negativeOne, one, zero, one, IntegerVectorOperationInfo.BinaryArity),
            (IntegerVectorOperation.UnsignedMin, allBits, one, zero, one, IntegerVectorOperationInfo.BinaryArity),
            (IntegerVectorOperation.UnsignedMax, allBits, one, zero, allBits, IntegerVectorOperationInfo.BinaryArity),
            (IntegerVectorOperation.Min3, three, two, one, one, IntegerVectorOperationInfo.TernaryArity),
            (IntegerVectorOperation.Max3, three, two, one, three, IntegerVectorOperationInfo.TernaryArity),
            (IntegerVectorOperation.Not, zero, zero, zero, allBits, IntegerVectorOperationInfo.UnaryArity),
            (IntegerVectorOperation.And, three, two, zero, two, IntegerVectorOperationInfo.BinaryArity),
            (IntegerVectorOperation.Or, one, two, zero, three, IntegerVectorOperationInfo.BinaryArity),
            (IntegerVectorOperation.Xor, three, two, zero, one, IntegerVectorOperationInfo.BinaryArity),
            (IntegerVectorOperation.Xnor, allBits, zero, zero, zero, IntegerVectorOperationInfo.BinaryArity),
            (IntegerVectorOperation.BitSelect, selectMask, selectTrue, selectFalse, selectExpected,
                IntegerVectorOperationInfo.TernaryArity),
            (IntegerVectorOperation.Xor3, one, two, four, seven, IntegerVectorOperationInfo.TernaryArity),
            (IntegerVectorOperation.ReverseBits, reverseInput, zero, zero, reverseExpected,
                IntegerVectorOperationInfo.UnaryArity),
            (IntegerVectorOperation.ShiftRight, shiftBeyondWord, eight, zero, four,
                IntegerVectorOperationInfo.BinaryArity),
            (IntegerVectorOperation.ShiftLeft, shiftBeyondWord, three, zero, six,
                IntegerVectorOperationInfo.BinaryArity),
            (IntegerVectorOperation.ArithmeticRight, shiftBeyondWord, signBit, zero, signExtendedHalf,
                IntegerVectorOperationInfo.BinaryArity),
            (IntegerVectorOperation.ShiftAdd, two, two, two, ten, IntegerVectorOperationInfo.TernaryArity),
            (IntegerVectorOperation.AddShift, one, two, two, twelve, IntegerVectorOperationInfo.TernaryArity),
            (IntegerVectorOperation.Add3, allBits, one, seven, seven, IntegerVectorOperationInfo.TernaryArity),
            (IntegerVectorOperation.SignedMin3, negativeOne, signBit, one, signBit,
                IntegerVectorOperationInfo.TernaryArity),
            (IntegerVectorOperation.SignedMax3, negativeOne, signBit, one, one,
                IntegerVectorOperationInfo.TernaryArity),
            (IntegerVectorOperation.SignedMedian3, negativeOne, signBit, one, negativeOne,
                IntegerVectorOperationInfo.TernaryArity),
            (IntegerVectorOperation.UnsignedMedian3, allBits, signBit, one, signBit,
                IntegerVectorOperationInfo.TernaryArity),
            (IntegerVectorOperation.ShiftOr, three, shiftBeyondWord, one, seven,
                IntegerVectorOperationInfo.TernaryArity),
            (IntegerVectorOperation.AndOr, three, two, four, six, IntegerVectorOperationInfo.TernaryArity),
            (IntegerVectorOperation.Or3, one, two, four, seven, IntegerVectorOperationInfo.TernaryArity),
            (IntegerVectorOperation.ExtractUnsigned, allBits, shiftBeyondWord, three, seven,
                IntegerVectorOperationInfo.TernaryArity)
        ];

        var covered = new HashSet<IntegerVectorOperation>();

        foreach (var test in cases)
        {
            if (!covered.Add(item: test.Operation)
                || IntegerVectorOperationInfo.GetArity(operation: test.Operation) != test.Arity
                || VectorIntegerEvaluator.Evaluate(
                    operation: test.Operation,
                    a: test.A,
                    b: test.B,
                    c: test.C)
                != test.Expected
                || string.IsNullOrWhiteSpace(
                    value: VectorIntegerHlslEmitter.Emit(
                        operation: test.Operation,
                        a: "x",
                        b: "y",
                        c: "z")))
            {
                throw
                    new InvalidOperationException(
                        message: $"Integer operation contract failed: {test.Operation}.");
            }
        }

        foreach (var operation in Enum.GetValues<IntegerVectorOperation>())
        {
            if (!covered.Contains(item: operation))
            {
                throw
                    new InvalidOperationException(
                        message: $"Missing integer operation contract: {operation}.");
            }
        }

        if (IntegerWord32.ReverseBits(value: IntegerWord32.ReverseBits(value: reverseInput)) != reverseInput
            || IntegerWord32.ReverseBits(value: one) != signBit
            || IntegerWord32.ReverseBits(value: allBits) != allBits
            || VectorIntegerEvaluator.Evaluate(
                operation: IntegerVectorOperation.ShiftRight,
                a: IntegerWord32.BitWidth,
                b: signBit)
            != signBit)
        {
            throw
                new InvalidOperationException(
                    message: "Integer word boundary contract failed.");
        }

        ExtendedVectorContracts.Verify();

        // Verify composition and target-specific operations without claiming shader execution.
        if (VectorIntegerHlslEmitter.Emit(
                operation: IntegerVectorOperation.MultiplyLow,
                a: "x+y",
                b: "z")
            != "((x+y)*(z))"
            || VectorIntegerHlslEmitter.Emit(
                operation: IntegerVectorOperation.Not,
                a: "x|y")
            != "(~(x|y))"
            || VectorIntegerHlslEmitter.Emit(
                operation: IntegerVectorOperation.ReverseBits,
                a: "x")
            != "reversebits(x)"
            || VectorIntegerHlslEmitter.Emit(
                operation: IntegerVectorOperation.SignedMin,
                a: "x",
                b: "y")
            != "asuint(min(asint(x),asint(y)))")
        {
            throw
                new InvalidOperationException(
                    message: "HLSL expression composition contract failed.");
        }
    }
}
