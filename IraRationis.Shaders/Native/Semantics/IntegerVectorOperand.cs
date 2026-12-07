namespace IraRationis.Shaders.Native.Semantics;

public readonly record struct IntegerVectorOperand(
    IntegerVectorOperandKind Kind,
    uint Value);
