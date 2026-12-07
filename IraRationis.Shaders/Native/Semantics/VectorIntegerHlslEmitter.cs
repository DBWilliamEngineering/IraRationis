using System;
using System.Globalization;

namespace IraRationis.Shaders.Native.Semantics;

/// <summary>Emits side-effect-free HLSL uint expressions for the same DWORD operation contract.</summary>
internal static class VectorIntegerHlslEmitter
{
    internal const string ZeroLiteral = "0u";

    private static readonly string ShiftMaskLiteral =
        IntegerWord32.ShiftCountMask.ToString(provider: CultureInfo.InvariantCulture) + "u";

    private static readonly string LowBitLiteral =
        IntegerWord32.LowBit.ToString(provider: CultureInfo.InvariantCulture) + "u";

    // Inputs must be trusted, side-effect-free HLSL uint expressions.
    // Parenthesize operands and compound results to preserve expression composition.
    internal static string Emit(
        IntegerVectorOperation operation,
        string a,
        string b = ZeroLiteral,
        string c = ZeroLiteral)
    {
        return operation switch
        {
            // Data movement
            IntegerVectorOperation.Move =>
                $"({a})",

            // Integer arithmetic
            IntegerVectorOperation.Add =>
                $"(({a})+({b}))",
            IntegerVectorOperation.Subtract =>
                $"(({a})-({b}))",
            IntegerVectorOperation.ReverseSubtract =>
                $"(({b})-({a}))",
            IntegerVectorOperation.MultiplyLow =>
                $"(({a})*({b}))",

            IntegerVectorOperation.Add3 =>
                $"(({a})+({b})+({c}))",

            // Signed selection
            IntegerVectorOperation.SignedMin =>
                $"asuint(min(asint({a}),asint({b})))",
            IntegerVectorOperation.SignedMax =>
                $"asuint(max(asint({a}),asint({b})))",

            IntegerVectorOperation.SignedMin3 =>
                $"asuint(min(min(asint({a}),asint({b})),asint({c})))",
            IntegerVectorOperation.SignedMax3 =>
                $"asuint(max(max(asint({a}),asint({b})),asint({c})))",
            IntegerVectorOperation.SignedMedian3 =>
                $"asuint(max(min(asint({a}),asint({b})),min(max(asint({a}),asint({b})),asint({c}))))",

            // Unsigned selection
            IntegerVectorOperation.UnsignedMin =>
                $"min({a},{b})",
            IntegerVectorOperation.UnsignedMax =>
                $"max({a},{b})",
            IntegerVectorOperation.Min3 =>
                $"min(min({a},{b}),{c})",
            IntegerVectorOperation.Max3 =>
                $"max(max({a},{b}),{c})",

            IntegerVectorOperation.UnsignedMedian3 =>
                $"max(min({a},{b}),min(max({a},{b}),{c}))",

            // Bitwise logic
            IntegerVectorOperation.Not =>
                $"(~({a}))",
            IntegerVectorOperation.And =>
                $"(({a})&({b}))",
            IntegerVectorOperation.Or =>
                $"(({a})|({b}))",
            IntegerVectorOperation.Xor =>
                $"(({a})^({b}))",
            IntegerVectorOperation.Xnor =>
                $"(~(({a})^({b})))",
            IntegerVectorOperation.BitSelect =>
                $"((({a})&({b}))|(~({a})&({c})))",
            IntegerVectorOperation.Xor3 =>
                $"(({a})^({b})^({c}))",

            IntegerVectorOperation.AndOr =>
                $"((({a})&({b}))|({c}))",
            IntegerVectorOperation.Or3 =>
                $"(({a})|({b})|({c}))",
            IntegerVectorOperation.ShiftOr =>
                $"((({a})<<(({b})&{ShiftMaskLiteral}))|({c}))",
            IntegerVectorOperation.ExtractUnsigned =>
                $"((({a})>>(({b})&{ShiftMaskLiteral}))&(({LowBitLiteral}<<(({c})&{ShiftMaskLiteral}))-{LowBitLiteral}))",

            // Bit permutation
            IntegerVectorOperation.ReverseBits =>
                $"reversebits({a})",

            // Logical and arithmetic shifts
            IntegerVectorOperation.ShiftRight =>
                $"(({b})>>(({a})&{ShiftMaskLiteral}))",
            IntegerVectorOperation.ShiftLeft =>
                $"(({b})<<(({a})&{ShiftMaskLiteral}))",
            IntegerVectorOperation.ArithmeticRight =>
                $"asuint(asint({b})>>(({a})&{ShiftMaskLiteral}))",

            // Combined shift and arithmetic
            IntegerVectorOperation.ShiftAdd =>
                $"((({a})<<(({b})&{ShiftMaskLiteral}))+({c}))",
            IntegerVectorOperation.AddShift =>
                $"((({a})+({b}))<<(({c})&{ShiftMaskLiteral}))",

            var _ => throw new ArgumentOutOfRangeException(
                paramName: nameof(operation),
                actualValue: operation,
                message: "Unsupported integer vector operation.")
        };
    }
}
