namespace IraRationis.Shaders.Native.Semantics;

/// <summary>Canonical semantic arity, independent of instruction encoding or backend.</summary>
internal static class IntegerVectorOperationInfo
{
    internal const int InvalidArity = 0;

    internal const int UnaryArity = 1;

    internal const int BinaryArity = 2;

    internal const int TernaryArity = 3;

    internal static int GetArity(
        IntegerVectorOperation operation)
    {
        return operation switch
        {
            IntegerVectorOperation.Move
                or IntegerVectorOperation.Not
                or IntegerVectorOperation.ReverseBits => UnaryArity,

            IntegerVectorOperation.Add
                or IntegerVectorOperation.Subtract
                or IntegerVectorOperation.ReverseSubtract
                or IntegerVectorOperation.MultiplyLow
                or IntegerVectorOperation.SignedMin
                or IntegerVectorOperation.SignedMax
                or IntegerVectorOperation.UnsignedMin
                or IntegerVectorOperation.UnsignedMax
                or IntegerVectorOperation.And
                or IntegerVectorOperation.Or
                or IntegerVectorOperation.Xor
                or IntegerVectorOperation.Xnor
                or IntegerVectorOperation.ShiftRight
                or IntegerVectorOperation.ShiftLeft
                or IntegerVectorOperation.ArithmeticRight => BinaryArity,

            IntegerVectorOperation.Min3
                or IntegerVectorOperation.Max3
                or IntegerVectorOperation.BitSelect
                or IntegerVectorOperation.Xor3
                or IntegerVectorOperation.ShiftAdd
                or IntegerVectorOperation.AddShift
                or IntegerVectorOperation.Add3
                or IntegerVectorOperation.SignedMin3
                or IntegerVectorOperation.SignedMax3
                or IntegerVectorOperation.SignedMedian3
                or IntegerVectorOperation.UnsignedMedian3
                or IntegerVectorOperation.ShiftOr
                or IntegerVectorOperation.AndOr
                or IntegerVectorOperation.Or3
                or IntegerVectorOperation.ExtractUnsigned => TernaryArity,

            var _ => InvalidArity
        };
    }
}
