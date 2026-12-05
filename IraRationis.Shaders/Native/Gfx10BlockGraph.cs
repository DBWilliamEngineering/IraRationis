/*
 * @file Gfx10BlockGraph.cs
 * @description Constructs a bounded structural control-flow graph from the existing GFX10 decoder.
 * @details Provides indexed basic blocks and compact predecessor lists for future dataflow and lowering.
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

namespace IraRationis.Shaders.Native;

public readonly record struct Gfx10BasicBlock(int FirstInstruction, int InstructionCount, int FirstSuccessor,
    int SecondSuccessor);

/// <summary>Structural control flow only. No instruction semantics, resource authority or execution admission.</summary>
public sealed class Gfx10BlockGraph
{
    private readonly Gfx10Instruction[] _instructions;
    private readonly Gfx10BasicBlock[] _blocks;
    private readonly int[] _predecessorOffsets;
    private readonly int[] _predecessors;
    private readonly int[] _reversePostOrder;

    private Gfx10BlockGraph(Gfx10Instruction[] instructions, Gfx10BasicBlock[] blocks,
        int[] predecessorOffsets, int[] predecessors, int[] reversePostOrder)
    {
        _instructions = instructions;
        _blocks = blocks;
        _predecessorOffsets = predecessorOffsets;
        _predecessors = predecessors;
        _reversePostOrder = reversePostOrder;
    }

    public ReadOnlySpan<Gfx10Instruction> Instructions
    {
        get
        {
            return _instructions;
        }
    }

    public ReadOnlySpan<Gfx10BasicBlock> Blocks
    {
        get
        {
            return _blocks;
        }
    }

    public int EdgeCount
    {
        get
        {
            return _predecessors.Length;
        }
    }

    public ReadOnlySpan<int> ReversePostOrder
    {
        get
        {
            return _reversePostOrder;
        }
    }

    public ReadOnlySpan<int> GetPredecessors(int block)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(block);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(block, _blocks.Length);

        return _predecessors.AsSpan(_predecessorOffsets[block],
            _predecessorOffsets[block + 1] - _predecessorOffsets[block]);
    }

    public static Gfx10BlockGraph Decode(ReadOnlySpan<byte> executable)
    {
        return Build(Gfx10ControlFlow.Decode(executable));
    }

    // The decoder owns instruction reachability and encoding validation. Graph construction adds
    // O(I + E) expected work after its sorted result, with O(I + E) bounded storage.
    private static Gfx10BlockGraph Build(Gfx10Instruction[] instructions)
    {
        if (instructions.Length == 0 || instructions[0].Offset != 0)
        {
            throw new InvalidDataException("GFX10 graph has no executable entry.");
        }

        var count = instructions.Length;
        var byOffset = new Dictionary<int, int>(count);
        var leaders = new bool[count];

        leaders[0] = true;

        for (var index = 0; index < count; index++)
        {
            var instruction = instructions[index];

            if (!byOffset.TryAdd(instruction.Offset, index) ||
                (index != 0 && instructions[index - 1].Next > instruction.Offset))
            {
                throw new InvalidDataException("GFX10 graph instruction ordering is invalid.");
            }

            if (index != 0 && (instructions[index - 1].Flow != Gfx10Flow.Next ||
                              instructions[index - 1].Next != instruction.Offset))
            {
                leaders[index] = true;
            }
        }

        foreach (var instruction in instructions)
        {
            switch (instruction.Flow)
            {
                case Gfx10Flow.Jump:
                case Gfx10Flow.Conditional:
                    leaders[FindInstruction(byOffset, instruction.Target)] = true;

                    if (instruction.Flow == Gfx10Flow.Conditional)
                    {
                        leaders[FindInstruction(byOffset, instruction.Next)] = true;
                    }

                    break;
                case Gfx10Flow.Next:
                    _ = FindInstruction(byOffset, instruction.Next);

                    break;
                case Gfx10Flow.End:
                    break;

                case Gfx10Flow.Indirect:
                    throw new NotSupportedException(
                        $"Unresolved indirect GFX10 control flow " +
                        $"at 0x{instruction.Offset:X}.");

                default:
                    throw new NotSupportedException("Unresolved control-flow edge in GFX10 graph.");
            }
        }

        var starts = new List<int>();
        var blockOfInstruction = new int[count];

        for (var index = 0; index < count; index++)
        {
            if (leaders[index])
            {
                starts.Add(index);
            }

            blockOfInstruction[index] = starts.Count - 1;
        }

        var blocks = new Gfx10BasicBlock[starts.Count];
        var predecessorOffsets = new int[blocks.Length + 1];

        for (var block = 0; block < blocks.Length; block++)
        {
            var first = starts[block];
            var end = block + 1 == blocks.Length ? count : starts[block + 1];
            var tail = instructions[end - 1];
            var successor = -1;
            var alternative = -1;

            if (tail.Flow is Gfx10Flow.Next or Gfx10Flow.Conditional)
            {
                successor = BlockAt(tail.Next);
            }

            if (tail.Flow == Gfx10Flow.Jump)
            {
                successor = BlockAt(tail.Target);
            }
            else if (tail.Flow == Gfx10Flow.Conditional)
            {
                var taken = BlockAt(tail.Target);

                if (taken != successor)
                {
                    alternative = taken;
                }
            }

            blocks[block] = new Gfx10BasicBlock(first, end - first, successor, alternative);

            if (successor >= 0)
            {
                predecessorOffsets[successor + 1]++;
            }

            if (alternative >= 0)
            {
                predecessorOffsets[alternative + 1]++;
            }
        }

        for (var block = 1; block < predecessorOffsets.Length; block++)
        {
            predecessorOffsets[block] = checked(predecessorOffsets[block] + predecessorOffsets[block - 1]);
        }

        var predecessors = new int[predecessorOffsets[^1]];
        var cursor = (int[])predecessorOffsets.Clone();

        for (var block = 0; block < blocks.Length; block++)
        {
            var descriptor = blocks[block];

            if (descriptor.FirstSuccessor >= 0)
            {
                predecessors[cursor[descriptor.FirstSuccessor]++] = block;
            }

            if (descriptor.SecondSuccessor >= 0)
            {
                predecessors[cursor[descriptor.SecondSuccessor]++] = block;
            }
        }

        return new Gfx10BlockGraph(instructions, blocks, predecessorOffsets, predecessors,
            BuildReversePostOrder(blocks));

        int BlockAt(int offset)
        {
            var index = FindInstruction(byOffset, offset);

            if (!leaders[index])
            {
                throw new InvalidDataException("GFX10 edge does not enter a block leader.");
            }

            return blockOfInstruction[index];
        }
    }

    // Iterative DFS avoids overflowing the managed stack on large or deeply nested programs.
    // A node enters the stack once, and each outgoing edge is examined once.
    private static int[] BuildReversePostOrder(ReadOnlySpan<Gfx10BasicBlock> blocks)
    {
        var visited = new bool[blocks.Length];
        var stack = new int[blocks.Length];
        var nextEdge = new byte[blocks.Length];
        var order = new int[blocks.Length];
        var depth = 1;
        var output = blocks.Length;
        stack[0] = 0;
        visited[0] = true;

        while (depth != 0)
        {
            var block = stack[depth - 1];
            var descriptor = blocks[block];

            if (nextEdge[block] == 2)
            {
                order[--output] = block;
                depth--;

                continue;
            }

            var successor = nextEdge[block]++ == 0 ? descriptor.FirstSuccessor : descriptor.SecondSuccessor;

            if (successor >= 0 && !visited[successor])
            {
                visited[successor] = true;
                stack[depth++] = successor;
            }
        }

        if (output != 0)
        {
            throw new InvalidDataException("GFX10 graph contains an unreachable block.");
        }

        return order;
    }

    private static int FindInstruction(Dictionary<int, int> byOffset, int offset)
    {
        if (!byOffset.TryGetValue(offset, out var index))
        {
            throw new InvalidDataException($"GFX10 graph edge missing instruction at 0x{offset:X}.");
        }

        return index;
    }
}
