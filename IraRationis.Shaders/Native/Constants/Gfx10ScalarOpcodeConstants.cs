namespace IraRationis.Shaders.Native.Constants;

/// <summary>
///     GFX10 scalar arithmetic and logical instruction opcodes.
///     Opcode identities are specific to their instruction encoding.
/// </summary>
internal static class Gfx10ScalarOpcodeConstants
{
    // SOP1 - Data Movement
    internal const int Sop1MoveB32Opcode = 0x03;

    // SOP1 - Bitwise Logical Operations
    internal const int Sop1NotB32Opcode = 0x07;

    // SOPK - Immediate Data Movement
    internal const int SopkMoveI32Opcode = 0x00;

    // SOP2 - Unsigned Integer Arithmetic
    internal const int Sop2AddU32Opcode = 0x00;

    internal const int Sop2SubtractU32Opcode = 0x01;

    // SOP2 - Signed Integer Arithmetic
    internal const int Sop2AddI32Opcode = 0x02;

    internal const int Sop2SubtractI32Opcode = 0x03;

    internal const int Sop2MultiplyI32Opcode = 0x26;

    // SOP2 - Signed Integer Selection
    internal const int Sop2MinI32Opcode = 0x06;

    internal const int Sop2MaxI32Opcode = 0x08;

    // SOP2 - Unsigned Integer Selection
    internal const int Sop2MinU32Opcode = 0x07;

    internal const int Sop2MaxU32Opcode = 0x09;

    // SOP2 - Bitwise Logical Operations
    internal const int Sop2AndB32Opcode = 0x0E;

    internal const int Sop2OrB32Opcode = 0x10;

    internal const int Sop2XorB32Opcode = 0x12;

    internal const int Sop2AndNotB32Opcode = 0x14;

    internal const int Sop2OrNotB32Opcode = 0x16;

    internal const int Sop2NandB32Opcode = 0x18;

    internal const int Sop2NorB32Opcode = 0x1A;

    internal const int Sop2XnorB32Opcode = 0x1C;

    // SOP2 - Logical Bit Shifts
    internal const int Sop2LogicalShiftLeftB32Opcode = 0x1E;

    internal const int Sop2LogicalShiftRightB32Opcode = 0x20;

    // SOP2 - Arithmetic Bit Shifts
    internal const int Sop2ArithmeticShiftRightI32Opcode = 0x22;

    // SOP1 - Whole-Quad Mask Operations
    internal const int Sop1WholeQuadB32Opcode = 0x09;

    internal const int Sop1WholeQuadB64Opcode = 0x0A;
}
