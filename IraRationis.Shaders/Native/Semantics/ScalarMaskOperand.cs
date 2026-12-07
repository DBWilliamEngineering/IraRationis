namespace IraRationis.Shaders.Native.Semantics;

public readonly record struct ScalarMaskOperand(
    ScalarMaskOperandKind Kind,
    int Selector,
    ulong Bits);
