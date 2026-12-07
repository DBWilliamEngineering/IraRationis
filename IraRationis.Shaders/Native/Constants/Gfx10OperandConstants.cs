namespace IraRationis.Shaders.Native.Constants;

/// <summary>
///     Shared GFX10 inline and literal operand selectors.
/// </summary>
internal static class Gfx10OperandConstants
{
    // Literal Operand
    internal const uint LiteralOperandSelector =
        byte.MaxValue;

    // Positive Inline Integer Operands
    internal const uint InlineIntegerZeroSelector =
        128U;

    internal const uint InlinePositiveIntegerSelectorEnd =
        192U;

    // Negative Inline Integer Operands
    internal const uint InlineNegativeIntegerSelectorStart =
        InlinePositiveIntegerSelectorEnd + 1U;

    internal const uint InlineNegativeIntegerSelectorEnd =
        208U;
}
