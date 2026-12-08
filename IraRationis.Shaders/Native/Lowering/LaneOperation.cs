namespace IraRationis.Shaders.Native.Lowering;

internal enum LaneOperation : byte
{
    NoOperation, Move, Scalar, Vector, FloatVector, Export, Compare, Conditional, Jump, End
}
