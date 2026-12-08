using IraRationis.Shaders.Native.Dataflow;
using IraRationis.Shaders.Native.Semantics;

namespace IraRationis.Shaders.Native.Lowering;

internal readonly record struct LaneInstruction(
    LaneOperation Operation, int Opcode, IntegerVectorOperation VectorOperation,
    LaneOperand[] Operands, int[] Writes)
{
    internal RegisterEffects Effects()
    {
        var reads = new List<int>(Operands.Length);
        foreach (var operand in Operands)
        {
            if (operand.Register >= 0)
            {
                // Preserve operand order, including duplicate reads.
                reads.Add(operand.Register);
            }
        }
        return new RegisterEffects(reads.ToArray(), Writes);
    }
}
