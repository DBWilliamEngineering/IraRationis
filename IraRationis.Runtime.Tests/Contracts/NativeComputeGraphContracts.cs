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
        VerifyTypedTerminators();
        VerifyConstantPcArithmetic();
        VerifyBlockLowering();

        Console.WriteLine("Native compute graph contracts passed (structural only).");
    }

    private static void VerifyTypedTerminators()
    {
        var duplicate = Decode([0xBF840000, 0xBF810000]);
        Require(duplicate.Terminators[0] == new Gfx10Terminator(Gfx10TerminatorKind.Conditional, 0, 1, 1) &&
                duplicate.EdgeCount == 1 && duplicate.GetBranchTargetInstruction(0) == 1 &&
                duplicate.GetInstructionBlock(1) == 1 && duplicate.HasProgramEnd,
            "logical conditional edges retain both roles");

        var direct = Decode([0xBF820001, 0xBF9F0000, 0xBF810000]);
        Require(direct.Terminators[0] == new Gfx10Terminator(Gfx10TerminatorKind.DirectJump, 0, -1, 1) &&
                direct.Terminators[1].Kind == Gfx10TerminatorKind.End,
            "direct and terminal edges");

        var fallthrough = Decode([0xBF840001, 0xBF800000, 0xBF810000]);
        Require(fallthrough.Terminators[1] == new Gfx10Terminator(Gfx10TerminatorKind.Fallthrough, 1, 2, -1),
            "fallthrough into a separately targeted block");
    }

    private static void VerifyConstantPcArithmetic()
    {
        // GETPC returns 4. Add 12 using inline integer, then carry into high DWORD.
        uint[] inline = [0xBE841F00, 0x80048C04, 0x82058005, 0xBE802004, 0xBF810000];
        var graph = Decode(inline);
        Require(graph.Terminators[0] == new Gfx10Terminator(Gfx10TerminatorKind.ResolvedIndirectJump, 3, -1, 1) &&
                graph.IsProvenPcRead(0) && graph.GetBranchTargetInstruction(3) == 4 &&
                graph.Instructions[3].Target == 16, "inline displacement proof");

        inline[1] = 0x8004048C;
        inline[2] = 0x82050580;
        Require(Decode(inline).Instructions[3].Target == 16, "commuted low and high addition");

        uint[] highLiteral = [0xBE841F00, 0x80049004, 0x8205FF05, 0, 0xBE802004, 0xBF810000];
        Require(Decode(highLiteral).Instructions[3].Target == 20, "high DWORD literal");
        highLiteral[3] = 1;
        RejectLongBranch(highLiteral);

        // A register-valued displacement cannot be proven from the adjacent sequence.
        inline[1] = 0x80040604;
        RejectLongBranch(inline);
        RejectLongBranch([0xBE802004, 0xBF810000]);
    }

    private static void VerifyBlockLowering()
    {
        uint[] words = [0xBE841F00, 0x80048C04, 0x82058005, 0xBE802004, 0xBF810000];
        var code = MemoryMarshal.AsBytes(words.AsSpan());
        var scalar = IraRationis.Shaders.Scalar.ScalarFlowCompiler.Lower(code);
        var wave = WaveRegisterCompiler.Lower(code, true, 2);
        Require(scalar.Contains("case 0u:", StringComparison.Ordinal) &&
                !scalar.Contains("case 4u:", StringComparison.Ordinal) &&
                scalar.Contains("step+=4u;", StringComparison.Ordinal) &&
                wave.Contains("step+=4u;", StringComparison.Ordinal) &&
                !wave.Contains("(pc==4u)", StringComparison.Ordinal),
            "scalar and wave lowering dispatch by basic block");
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
