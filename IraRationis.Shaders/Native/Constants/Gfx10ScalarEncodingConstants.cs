namespace IraRationis.Shaders.Native.Constants;

/// <summary>
///     Defines the instruction encoding fields used by GFX10
///     scalar arithmetic and logical instructions.
/// </summary>
internal static class Gfx10ScalarEncodingConstants
{
    // Instruction Widths
    internal const int BaseInstructionBytes =
        sizeof(uint);

    internal const int LiteralInstructionBytes =
        BaseInstructionBytes + sizeof(uint);

    // Source Operand Encoding
    internal const uint ScalarSourceSelectorMask =
        byte.MaxValue;

    internal const int ScalarSecondSourceShift = 8;

    // Destination Operand Encoding
    internal const int ScalarDestinationShift = 16;

    internal const uint ScalarDestinationRegisterMask =
        0x7FU;

    // SOPK Immediate Encoding
    internal const uint ScalarImmediateMask =
        ushort.MaxValue;

    // Architectural Register Limits
    internal const uint MaximumScalarRegisterIndex =
        105U;
}
