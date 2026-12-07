namespace IraRationis.Shaders.Native.Constants;

/// <summary>Existing IRX integer VALU admission values; not an independent ISA verification.</summary>
internal static class Gfx10IntegerVectorOpcodeConstants
{
    internal const int Vop1MoveOpcode = 1;

    internal const int Vop1NotOpcode = 0x37;

    internal const int Vop1ReverseBitsOpcode = 0x38;

    internal const int Vop2SignedMinOpcode = 0x11;

    internal const int Vop2SignedMaxOpcode = 0x12;

    internal const int Vop2UnsignedMinOpcode = 0x13;

    internal const int Vop2UnsignedMaxOpcode = 0x14;

    internal const int Vop2ShiftRightOpcode = 0x16;

    internal const int Vop2ArithmeticRightOpcode = 0x18;

    internal const int Vop2ShiftLeftOpcode = 0x1a;

    internal const int Vop2AndOpcode = 0x1b;

    internal const int Vop2OrOpcode = 0x1c;

    internal const int Vop2XorOpcode = 0x1d;

    internal const int Vop2XnorOpcode = 0x1e;

    internal const int Vop2AddOpcode = 0x25;

    internal const int Vop2SubtractOpcode = 0x26;

    internal const int Vop2ReverseSubtractOpcode = 0x27;

    internal const int Vop3MultiplyLowOpcode = 0x169;

    internal const int Vop3MultiplyLowOpcodeLegacyAlias = 0x16b;

    internal const int Vop3BitSelectOpcode = 0x14a;

    internal const int Vop3Min3Opcode = 0x153;

    internal const int Vop3Max3Opcode = 0x156;

    internal const int Vop3Xor3Opcode = 0x178;

    internal const int Vop3ShiftAddOpcode = 0x346;

    internal const int Vop3AddShiftOpcode = 0x347;

    // RDNA2 ISA reference guide, section 12.12, modifier-free VOP3A.
    internal const int Vop3ExtractUnsignedOpcode = 0x148;

    internal const int Vop3SignedMin3Opcode = 0x152;

    internal const int Vop3SignedMax3Opcode = 0x155;

    internal const int Vop3SignedMedian3Opcode = 0x158;

    internal const int Vop3UnsignedMedian3Opcode = 0x159;

    internal const int Vop3BitCountAddOpcode = 0x364;

    internal const int Vop3MaskBitCountLowOpcode = 0x365;

    internal const int Vop3MaskBitCountHighOpcode = 0x366;

    internal const int Vop3Add3Opcode = 0x36D;

    internal const int Vop3ShiftOrOpcode = 0x36F;

    internal const int Vop3AndOrOpcode = 0x371;

    internal const int Vop3Or3Opcode = 0x372;
}
