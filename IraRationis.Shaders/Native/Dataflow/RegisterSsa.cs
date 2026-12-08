using System.Numerics;

namespace IraRationis.Shaders.Native.Dataflow;

/// <summary>
/// Block-argument SSA: every live-in has a typed-by-register block parameter.
/// Each predecessor supplies its own definition, including loop backedges.
/// No undefined register is silently initialized. Semantics remain the caller's
/// responsibility; this pass cannot admit an instruction on its own.
/// </summary>
internal sealed class RegisterSsa
{
    private const int MaximumRegisters = 512;
    private readonly SsaBlock[] _blocks;
    private readonly SsaInstruction[] _instructions;
    private readonly SsaEdge[] _edges;
    private readonly int[] _valueRegisters;
    private readonly int[] _entryValues;

    private RegisterSsa(SsaBlock[] blocks, SsaInstruction[] instructions,
        SsaEdge[] edges, int[] valueRegisters, int[] entryValues)
    {
        _blocks = blocks;
        _instructions = instructions;
        _edges = edges;
        _valueRegisters = valueRegisters;
        _entryValues = entryValues;
    }

    internal ReadOnlySpan<SsaBlock> Blocks
    {
        get
        {
            return _blocks;
        }
    }

    internal ReadOnlySpan<SsaInstruction> Instructions
    {
        get
        {
            return _instructions;
        }
    }

    internal ReadOnlySpan<SsaEdge> Edges
    {
        get
        {
            return _edges;
        }
    }

    internal ReadOnlySpan<int> ValueRegisters
    {
        get
        {
            return _valueRegisters;
        }
    }

    internal ReadOnlySpan<int> EntryValues
    {
        get
        {
            return _entryValues;
        }
    }


    internal static RegisterSsa Build(Gfx10BlockGraph graph, int registerCount,
        ReadOnlySpan<RegisterEffects> effects, ReadOnlySpan<int> entryRegisters)
    {
        if (registerCount is < 1 or > MaximumRegisters || effects.Length != graph.Instructions.Length)
        {
            throw new ArgumentException("Register SSA requires complete decoded effects and a bounded register bank.");
        }

        var blockCount = graph.Blocks.Length;
        var wordCount = (registerCount + 63) / 64;
        var words = checked(blockCount * wordCount);
        var use = new ulong[words];
        var def = new ulong[words];
        var live = new ulong[words];
        var valueRegisters = new List<int>();
        var entry = new int[registerCount];
        Array.Fill(entry, -1);

        foreach (var register in entryRegisters)
        {
            ValidateRegister(register, registerCount);
            if (entry[register] >= 0)
            {
                throw new InvalidDataException("Duplicate shader invocation input register.");
            }
            entry[register] = AddValue(valueRegisters, register);
        }

        Span<ulong> instructionWrites = stackalloc ulong[wordCount];
        for (var block = 0; block < blockCount; block++)
        {
            var descriptor = graph.Blocks[block];
            var blockUse = use.AsSpan(block * wordCount, wordCount);
            var blockDef = def.AsSpan(block * wordCount, wordCount);
            for (var index = descriptor.FirstInstruction; index < descriptor.FirstInstruction + descriptor.InstructionCount; index++)
            {
                var effect = effects[index];
                if (effect.Reads is null || effect.Writes is null)
                {
                    throw new InvalidDataException($"No semantic effects for instruction {index}.");
                }
                foreach (var register in effect.Reads)
                {
                    ValidateRegister(register, registerCount);
                    if (!Contains(blockDef, register))
                    {
                        Set(blockUse, register);
                    }
                }
                instructionWrites.Clear();
                foreach (var register in effect.Writes)
                {
                    ValidateRegister(register, registerCount);
                    if (Contains(instructionWrites, register))
                    {
                        throw new InvalidDataException($"Duplicate register write in instruction {index}.");
                    }
                    Set(instructionWrites, register);
                    Set(blockDef, register);
                }
            }
        }

        SolveLiveness(graph, wordCount, use, def, live);
        var blocks = new SsaBlock[blockCount];
        for (var block = 0; block < blockCount; block++)
        {
            var bits = live.AsSpan(block * wordCount, wordCount);
            var count = 0;
            foreach (var word in bits)
            {
                count += BitOperations.PopCount(word);
            }
            var registers = new int[count];
            var parameters = new int[count];
            var cursor = 0;
            for (var wordIndex = 0; wordIndex < bits.Length; wordIndex++)
            {
                var word = bits[wordIndex];
                while (word != 0)
                {
                    var register = wordIndex * 64 + BitOperations.TrailingZeroCount(word);
                    registers[cursor] = register;
                    parameters[cursor++] = AddValue(valueRegisters, register);
                    word &= word - 1;
                }
            }
            blocks[block] = new SsaBlock(registers, parameters);
        }

        var edges = new List<SsaEdge>(checked(graph.EdgeCount + 1));
        edges.Add(new SsaEdge(-1, 0, BindArguments(blocks[0], entry)));
        var instructions = new SsaInstruction[effects.Length];
        var current = new int[registerCount];
        for (var block = 0; block < blockCount; block++)
        {
            Array.Fill(current, -1);
            var parameters = blocks[block];
            for (var index = 0; index < parameters.Registers.Length; index++)
            {
                current[parameters.Registers[index]] = parameters.Parameters[index];
            }
            var descriptor = graph.Blocks[block];
            for (var index = descriptor.FirstInstruction; index < descriptor.FirstInstruction + descriptor.InstructionCount; index++)
            {
                var effect = effects[index];
                var inputs = new int[effect.Reads.Length];
                var outputs = new int[effect.Writes.Length];
                for (var operand = 0; operand < inputs.Length; operand++)
                {
                    inputs[operand] = RequireDefinition(current, effect.Reads[operand]);
                }
                for (var operand = 0; operand < outputs.Length; operand++)
                {
                    var register = effect.Writes[operand];
                    var value = AddValue(valueRegisters, register);
                    current[register] = value;
                    outputs[operand] = value;
                }
                instructions[index] = new SsaInstruction(inputs, outputs);
            }
            AddEdge(block, descriptor.FirstSuccessor, blocks, current, edges);
            AddEdge(block, descriptor.SecondSuccessor, blocks, current, edges);
        }
        return new RegisterSsa(blocks, instructions, edges.ToArray(), valueRegisters.ToArray(), entry);
    }

    private static void SolveLiveness(Gfx10BlockGraph graph, int wordCount,
        ulong[] use, ulong[] def, ulong[] live)
    {
        var count = graph.Blocks.Length;
        var queue = new Queue<int>(count);
        var queued = new bool[count];
        var order = graph.ReversePostOrder;
        if (order.Length != count)
        {
            throw new InvalidDataException("SSA requires a fully reachable control-flow graph.");
        }
        for (var index = count - 1; index >= 0; index--)
        {
            var block = order[index];
            queue.Enqueue(block);
            queued[block] = true;
        }
        while (queue.TryDequeue(out var block))
        {
            queued[block] = false;
            var descriptor = graph.Blocks[block];
            var start = block * wordCount;
            var changed = false;
            for (var word = 0; word < wordCount; word++)
            {
                var successorBits = ReadLive(live, descriptor.FirstSuccessor, wordCount, word)
                    | ReadLive(live, descriptor.SecondSuccessor, wordCount, word);
                var next = use[start + word] | (successorBits & ~def[start + word]);
                if (next != live[start + word])
                {
                    live[start + word] = next;
                    changed = true;
                }
            }
            if (!changed)
            {
                continue;
            }
            foreach (var predecessor in graph.GetPredecessors(block))
            {
                if (!queued[predecessor])
                {
                    queue.Enqueue(predecessor);
                    queued[predecessor] = true;
                }
            }
        }
    }

    private static ulong ReadLive(ulong[] live, int block, int wordCount, int word)
    {
        return block < 0 ? 0UL : live[block * wordCount + word];
    }

    private static void AddEdge(int from, int to, SsaBlock[] blocks, int[] current, List<SsaEdge> edges)
    {
        if (to >= 0)
        {
            edges.Add(new SsaEdge(from, to, BindArguments(blocks[to], current)));
        }
    }

    private static int[] BindArguments(SsaBlock target, int[] definitions)
    {
        var result = new int[target.Registers.Length];
        for (var index = 0; index < result.Length; index++)
        {
            result[index] = RequireDefinition(definitions, target.Registers[index]);
        }
        return result;
    }

    private static int RequireDefinition(int[] definitions, int register)
    {
        var value = definitions[register];
        if (value < 0)
        {
            throw new InvalidDataException($"Register {register} has no reaching definition or invocation binding.");
        }
        return value;
    }

    private static int AddValue(List<int> values, int register)
    {
        var value = values.Count;
        values.Add(register);
        return value;
    }

    private static bool Contains(ReadOnlySpan<ulong> words, int register)
    {
        return (words[register >> 6] & (1UL << (register & 63))) != 0;
    }

    private static void Set(Span<ulong> words, int register)
    {
        words[register >> 6] |= 1UL << (register & 63);
    }

    private static void ValidateRegister(int register, int count)
    {
        if ((uint)register >= (uint)count)
        {
            throw new InvalidDataException($"Register {register} exceeds the declared architectural register bank.");
        }
    }
}
