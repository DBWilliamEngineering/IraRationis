namespace IraRationis.Shaders.Native.Dataflow;

// Predecessor -1 denotes the external shader invocation, never a CFG block.
internal readonly record struct SsaEdge(int Predecessor, int Successor, int[] Arguments);
