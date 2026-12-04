/*
 * @file NativeComputeGraphContracts.cs
 * @description Authored structural graph regressions for branches, merges, cycles and invalid targets.
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Runtime.InteropServices;
using IraRationis.Shaders.Native;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class NativeComputeGraphContracts
{
    internal static void Run()
    {
        // Conditional at 0; fallthrough 4 -> 8; taken 12; both merge at 16.
        var diamond = Decode([0xBF840002, 0xBF800000, 0xBF820001, 0xBF800000, 0xBF810000]);
        Require(diamond.Blocks.Length == 4 && diamond.EdgeCount == 4 &&
                diamond.Blocks[0] == new Gfx10BasicBlock(0, 1, 1, 2) &&
                diamond.Blocks[1] == new Gfx10BasicBlock(1, 2, 3, -1) &&
                diamond.GetPredecessors(3).SequenceEqual([1, 2]) &&
                diamond.ReversePostOrder.SequenceEqual([0, 2, 1, 3]), "diamond merge");

        // A conditional loop with an exit. Predecessor list must include the back edge.
        var loop = Decode([0xBF840001, 0xBF82FFFE, 0xBF810000]);
        Require(loop.Blocks.Length == 3 && loop.EdgeCount == 3 &&
                loop.GetPredecessors(0).SequenceEqual([1]) &&
                loop.ReversePostOrder.SequenceEqual([0, 2, 1]), "back edge");

        // Taken target and fallthrough are identical: exactly one graph edge.
        var duplicate = Decode([0xBF840000, 0xBF810000]);
        Require(duplicate.Blocks.Length == 2 && duplicate.EdgeCount == 1 &&
                duplicate.GetPredecessors(1).SequenceEqual([0]), "deduplicated edge");

        // Unreachable padding cannot become a block or an edge.
        var dead = Decode([0xBF820001, 0xBF9F0000, 0xBF810000]);
        Require(dead.Instructions.Length == 2 && dead.Blocks.Length == 2 && dead.EdgeCount == 1,
            "unreachable code");

        // Branch into the second DWORD of a literal instruction.
        Reject([0xBF840001, 0x7E0002FF, 0x12345678, 0xBF810000]);
        Reject([0xBF820100, 0xBF810000]);
        Reject([0xBF800000]);

        VerifyLongBranches();

        Console.WriteLine("Native compute graph contracts passed (structural only).");
    }

    private static void VerifyLongBranches()
    {
        // Entry conditional: exit at 24 or execute a subtraction trampoline at 4.
        // GETPC returns 8; subtracting 8 targets the initial conditional at 0.
        uint[] subtract =
        [
            0xBF840005, 0xBE881F00, 0x8088FF08, 8,
            0x82898009, 0xBE802008, 0xBF810000
        ];
        var graph = Decode(subtract);
        Require(graph.Instructions[4].Flow == Gfx10Flow.Jump &&
                graph.Instructions[4].Target == 0 && graph.EdgeCount == 3,
            "borrow-propagating long backward branch");

        // Addition with a negative displacement must retain its existing contract.
        uint[] addNegative =
        [
            0xBF840005, 0xBE881F00, 0x8008FF08, 0xFFFFFFF8,
            0x8209C109, 0xBE802008, 0xBF810000
        ];
        Require(Decode(addNegative).Instructions[4].Target == 0, "signed add backward branch");

        // Forward target at 20. GETPC at 0 returns 4; add 16.
        uint[] addPositive = [0xBE841F00, 0x8004FF04, 16, 0x82058005, 0xBE802004, 0xBF810000];
        Require(Decode(addPositive).Instructions[3].Target == 20, "add forward branch");

        // Reject mixed carry/borrow, wrong high source, wrong destination pair,
        // out-of-range magnitude, non-aligned target and a branch into the sequence.
        foreach (var (index, word) in new (int, uint)[]
                 {
                     (4, 0x82098009), (4, 0x82898109), (4, 0x828B8009),
                     (3, 0x80000000), (3, 9), (0, 0xBF840003)
                 })
        {
            var invalid = (uint[])subtract.Clone();
            invalid[index] = word;
            RejectLongBranch(invalid);
        }
    }

    private static void RejectLongBranch(uint[] words)
    {
        try
        {
            _ = Decode(words);
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            return;
        }

        throw new InvalidOperationException("Invalid GFX10 long branch was admitted.");
    }

    private static Gfx10BlockGraph Decode(uint[] words)
    {
        return Gfx10BlockGraph.Decode(MemoryMarshal.AsBytes(words.AsSpan()));
    }

    private static void Reject(uint[] words)
    {
        try
        {
            _ = Decode(words);
        }
        catch (InvalidDataException)
        {
            return;
        }

        throw new InvalidOperationException("Invalid GFX10 graph was admitted.");
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"GFX10 graph contract failed: {reason}.");
        }
    }
}
