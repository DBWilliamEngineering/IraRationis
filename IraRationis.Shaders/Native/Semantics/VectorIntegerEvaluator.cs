namespace IraRationis.Shaders.Native.Semantics;

/// <summary>Pure modifier-free 32-bit VALU semantics. No EXEC or VCC updates.</summary>
internal static class VectorIntegerEvaluator
{
    internal static uint Evaluate(
        IntegerVectorOperation operation,
        uint a,
        uint b = IntegerWord32.Zero,
        uint c = IntegerWord32.Zero)
    {
        // Guest DWORD arithmetic wraps, even in a checked host build.
        unchecked
        {
            return operation switch
            {
                // Data movement
                IntegerVectorOperation.Move =>
                    a,

                // Integer arithmetic
                IntegerVectorOperation.Add =>
                    a + b,
                IntegerVectorOperation.Subtract =>
                    a - b,
                IntegerVectorOperation.ReverseSubtract =>
                    b - a,
                IntegerVectorOperation.MultiplyLow =>
                    a * b,

                IntegerVectorOperation.Add3 =>
                    a + b + c,

                // Signed selection
                IntegerVectorOperation.SignedMin =>
                    (uint)Math.Min(
                        val1: (int)a,
                        val2: (int)b),
                IntegerVectorOperation.SignedMax =>
                    (uint)Math.Max(
                        val1: (int)a,
                        val2: (int)b),

                IntegerVectorOperation.SignedMin3 =>
                    (uint)Math.Min(
                        val1: Math.Min(
                            val1: (int)a,
                            val2: (int)b),
                        val2: (int)c),
                IntegerVectorOperation.SignedMax3 =>
                    (uint)Math.Max(
                        val1: Math.Max(
                            val1: (int)a,
                            val2: (int)b),
                        val2: (int)c),
                IntegerVectorOperation.SignedMedian3 =>
                    (uint)IntegerWord32.Median(
                        first: (int)a,
                        second: (int)b,
                        third: (int)c),

                // Unsigned selection
                IntegerVectorOperation.UnsignedMin =>
                    Math.Min(
                        val1: a,
                        val2: b),
                IntegerVectorOperation.UnsignedMax =>
                    Math.Max(
                        val1: a,
                        val2: b),
                IntegerVectorOperation.Min3 =>
                    Math.Min(
                        val1: Math.Min(
                            val1: a,
                            val2: b),
                        val2: c),
                IntegerVectorOperation.Max3 =>
                    Math.Max(
                        val1: Math.Max(
                            val1: a,
                            val2: b),
                        val2: c),

                IntegerVectorOperation.UnsignedMedian3 =>
                    IntegerWord32.Median(
                        first: a,
                        second: b,
                        third: c),

                // Bitwise logic
                IntegerVectorOperation.Not =>
                    ~a,
                IntegerVectorOperation.And =>
                    a & b,
                IntegerVectorOperation.Or =>
                    a | b,
                IntegerVectorOperation.Xor =>
                    a ^ b,
                IntegerVectorOperation.Xnor =>
                    ~(a ^ b),
                IntegerVectorOperation.BitSelect =>
                    (a & b) | (~a & c),
                IntegerVectorOperation.Xor3 =>
                    a ^ b ^ c,

                IntegerVectorOperation.AndOr =>
                    (a & b) | c,
                IntegerVectorOperation.Or3 =>
                    a | b | c,
                IntegerVectorOperation.ShiftOr =>
                    (a << (int)(b & IntegerWord32.ShiftCountMask)) | c,
                IntegerVectorOperation.ExtractUnsigned =>
                    IntegerWord32.ExtractUnsigned(
                        value: a,
                        offset: b,
                        width: c),

                // Bit permutation
                IntegerVectorOperation.ReverseBits =>
                    IntegerWord32.ReverseBits(value: a),

                // Logical and arithmetic shifts
                IntegerVectorOperation.ShiftRight =>
                    b >> (int)(a & IntegerWord32.ShiftCountMask),
                IntegerVectorOperation.ShiftLeft =>
                    b << (int)(a & IntegerWord32.ShiftCountMask),
                IntegerVectorOperation.ArithmeticRight =>
                    (uint)((int)b >> (int)(a & IntegerWord32.ShiftCountMask)),

                // Combined shift and arithmetic
                IntegerVectorOperation.ShiftAdd =>
                    (a << (int)(b & IntegerWord32.ShiftCountMask)) + c,
                IntegerVectorOperation.AddShift =>
                    (a + b) << (int)(c & IntegerWord32.ShiftCountMask),

                var _ => throw new ArgumentOutOfRangeException(
                    paramName: nameof(operation),
                    actualValue: operation,
                    message: "Unsupported integer vector operation.")
            };
        }
    }
}
