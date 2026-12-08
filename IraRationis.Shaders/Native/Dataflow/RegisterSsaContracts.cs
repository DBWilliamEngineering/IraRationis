using System.Buffers.Binary;

namespace IraRationis.Shaders.Native.Dataflow;

internal static class RegisterSsaContracts
{
    internal static void Verify()
    {
        // These are authored CFG shapes and synthetic register effects, not shader execution tests.
        var diamond = Decode([0xbf840002, 0xbf800000, 0xbf820001, 0xbf800000, 0xbf810000]);
        var merge = RegisterSsa.Build(diamond, 4,
            [new([1], []), new([], [0]), new([], []), new([], [0]), new([0], [])], [1]);
        var join = diamond.GetInstructionBlock(4);
        var incoming = new List<int>();
        foreach (var edge in merge.Edges)
        {
            if (edge.Successor == join)
            {
                Require(edge.Arguments.Length == 1, "Diamond argument count");
                incoming.Add(edge.Arguments[0]);
            }
        }
        Require(incoming.Count == 2 && incoming[0] != incoming[1], "Distinct predecessor definitions");
        Require(merge.Instructions[4].Inputs[0] == merge.Blocks[join].Parameters[0], "Join use");

        var loop = Decode([0xbf800000, 0xbf800000, 0xbf85fffe, 0xbf810000]);
        var loopSsa = RegisterSsa.Build(loop, 4,
            [new([], [0]), new([0], [0]), new([1], []), new([0], [])], [1]);
        var header = loop.GetInstructionBlock(1);
        var backedge = false;
        foreach (var edge in loopSsa.Edges)
        {
            if (edge.Predecessor == header && edge.Successor == header)
            {
                backedge = true;
                Require(edge.Arguments[0] == loopSsa.Instructions[1].Outputs[0], "Backedge definition");
            }
        }
        Require(backedge, "Loop edge");
        Require(loopSsa.Instructions[1].Inputs[0] != loopSsa.Instructions[1].Outputs[0], "Read-before-write");

        var entryLoop = Decode([0xbf800000, 0xbf85fffe, 0xbf810000]);
        RegisterEffects[] entryEffects = [new([0], [0]), new([1], []), new([0], [])];
        var entrySsa = RegisterSsa.Build(entryLoop, 4, entryEffects, [0, 1]);
        Require(entrySsa.Edges[0].Predecessor == -1 && entrySsa.Edges[0].Successor == 0, "External invocation edge");
        Require(entrySsa.Edges[0].Arguments[0] == entrySsa.EntryValues[0], "Entry binding");
        ExpectRefused(entryLoop, entryEffects, [1]);
        ExpectRefused(Decode([0xbf810000]), [new([], [0, 0])], []);
        ExpectRefused(Decode([0xbf810000]), [new([4], [])], []);
    }

    private static Gfx10BlockGraph Decode(ReadOnlySpan<uint> words)
    {
        var bytes = new byte[checked(words.Length * sizeof(uint))];
        for (var index = 0; index < words.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(index * sizeof(uint)), words[index]);
        }
        return Gfx10BlockGraph.Decode(bytes);
    }

    private static void ExpectRefused(Gfx10BlockGraph graph, RegisterEffects[] effects, int[] entry)
    {
        try
        {
            _ = RegisterSsa.Build(graph, 4, effects, entry);
        }
        catch (InvalidDataException)
        {
            return;
        }
        throw new InvalidOperationException("Invalid SSA contract was admitted.");
    }

    private static void Require(bool condition, string contract)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"SSA contract failed: {contract}.");
        }
    }
}
