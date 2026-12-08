namespace IraRationis.Shaders.Native.Dataflow;

// One instruction's complete architectural register effects, including implicit
// reads (EXEC, SCC, VCC) and old destination values for masked writes.
internal readonly record struct RegisterEffects(int[] Reads, int[] Writes);
