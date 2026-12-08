namespace IraRationis.Shaders.Native.Lowering;

// A DWORD is bit-preserving; signedness belongs to the operation, not the register.
internal readonly record struct LaneOperand(int Register, uint Constant)
{
    internal static LaneOperand Immediate(uint value)
    {
        return new LaneOperand(-1, value);
    }

    internal static LaneOperand Read(int register)
    {
        return new LaneOperand(register, 0);
    }
}
