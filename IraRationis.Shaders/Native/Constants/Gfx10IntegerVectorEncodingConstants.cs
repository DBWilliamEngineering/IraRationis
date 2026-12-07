namespace IraRationis.Shaders.Native.Constants;

/// <summary>Encoding fields and operand selectors admitted by the integer VALU decoder.</summary>
internal static class Gfx10IntegerVectorEncodingConstants
{
    // Existing decoder admission limits, not a claim about every architectural register.
    internal const int MinimumVectorRegisters = 1;

    internal const int MaximumVectorRegisters = 256;

    internal const uint ScalarRegisterSelectorLimit = 102U;

    internal const uint VectorRegisterSelectorBase = 256U;

    internal const uint OperandSelectorMask = 0x1FFU;

    internal const uint VectorRegisterIndexMask = 0xFFU;

    internal const int Vop12DestinationShift = 17;

    internal const int SecondOperandShift = 9;

    internal const int ThirdOperandShift = 18;

    internal const int ShortInstructionBytes = sizeof(uint);

    internal const int ExtendedInstructionBytes = sizeof(ulong);

    internal const uint Vop3Word0ModifierMask = 0x0000FF00U;

    internal const uint Vop3Word1ModifierMask = 0xF8000000U;

    internal const uint NoModifiers = 0U;

    internal const uint LiteralOperandSelector = 255U;

    internal const uint InlineIntegerSelectorStart = 128U;

    internal const uint InlinePositiveIntegerSelectorEnd = 192U;

    internal const uint InlineIntegerSelectorEnd = 208U;

    internal const uint InlineFloatPositiveHalf = 240U;

    internal const uint InlineFloatNegativeHalf = 241U;

    internal const uint InlineFloatPositiveOne = 242U;

    internal const uint InlineFloatNegativeOne = 243U;

    internal const uint InlineFloatPositiveTwo = 244U;

    internal const uint InlineFloatNegativeTwo = 245U;

    internal const uint InlineFloatPositiveFour = 246U;

    internal const uint InlineFloatNegativeFour = 247U;

    internal const uint InlineFloatSelectorStart = InlineFloatPositiveHalf;

    internal const uint InlineFloatSelectorEnd = InlineFloatNegativeFour;

    internal const uint FloatPositiveHalfBits = 0x3F000000U;

    internal const uint FloatNegativeHalfBits = 0xBF000000U;

    internal const uint FloatPositiveOneBits = 0x3F800000U;

    internal const uint FloatNegativeOneBits = 0xBF800000U;

    internal const uint FloatPositiveTwoBits = 0x40000000U;

    internal const uint FloatNegativeTwoBits = 0xC0000000U;

    internal const uint FloatPositiveFourBits = 0x40800000U;

    internal const uint FloatNegativeFourBits = 0xC0800000U;
}
