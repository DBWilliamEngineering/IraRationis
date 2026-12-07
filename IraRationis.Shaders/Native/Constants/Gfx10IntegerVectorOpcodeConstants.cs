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
}
