// /*
//  * @file NativeComputeGraphContracts.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Contracts\NativeComputeGraphContracts.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file NativeComputeGraphContracts.cs
 * @description Authored structural graph regressions for branches, merges, cycles and invalid targets.
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Runtime.InteropServices;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Scalar;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class NativeComputeGraphContracts
{
    internal static void Run()
    {
        // Conditional at 0; fallthrough 4 -> 8; taken 12; both merge at 16.
        var diamond = Decode(words: [0xBF840002, 0xBF800000, 0xBF820001, 0xBF800000, 0xBF810000]);

        Require(
            condition: diamond.Blocks.Length == 4
            && diamond.EdgeCount == 4
            && diamond.Blocks[index: 0]
            == new Gfx10BasicBlock(
                FirstInstruction: 0,
                InstructionCount: 1,
                FirstSuccessor: 1,
                SecondSuccessor: 2)
            && diamond.Blocks[index: 1]
            == new Gfx10BasicBlock(
                FirstInstruction: 1,
                InstructionCount: 2,
                FirstSuccessor: 3,
                SecondSuccessor: -1)
            && diamond
                .GetPredecessors(block: 3)
                .SequenceEqual(other: [1, 2])
            && diamond.ReversePostOrder.SequenceEqual(other: [0, 2, 1, 3]),
            reason: "diamond merge");

        // A conditional loop with an exit. Predecessor list must include the back edge.
        var loop = Decode(words: [0xBF840001, 0xBF82FFFE, 0xBF810000]);

        Require(
            condition: loop.Blocks.Length == 3
            && loop.EdgeCount == 3
            && loop
                .GetPredecessors(block: 0)
                .SequenceEqual(other: [1])
            && loop.ReversePostOrder.SequenceEqual(other: [0, 2, 1]),
            reason: "back edge");

        // Taken target and fallthrough are identical: exactly one graph edge.
        var duplicate = Decode(words: [0xBF840000, 0xBF810000]);

        Require(
            condition: duplicate.Blocks.Length == 2
            && duplicate.EdgeCount == 1
            && duplicate
                .GetPredecessors(block: 1)
                .SequenceEqual(other: [0]),
            reason: "deduplicated edge");

        // Unreachable padding cannot become a block or an edge.
        var dead = Decode(words: [0xBF820001, 0xBF9F0000, 0xBF810000]);

        Require(
            condition: dead.Instructions.Length == 2 && dead.Blocks.Length == 2 && dead.EdgeCount == 1,
            reason: "unreachable code");

        // Branch into the second DWORD of a literal instruction.
        Reject(words: [0xBF840001, 0x7E0002FF, 0x12345678, 0xBF810000]);
        Reject(words: [0xBF820100, 0xBF810000]);
        Reject(words: [0xBF800000]);

        VerifyLongBranches();
        VerifyTypedTerminators();
        VerifyConstantPcArithmetic();
        VerifyBlockLowering();

        Console.WriteLine(value: "Native compute graph contracts passed (structural only).");
    }

    private static void VerifyTypedTerminators()
    {
        var duplicate = Decode(words: [0xBF840000, 0xBF810000]);

        Require(
            condition: duplicate.Terminators[index: 0]
            == new Gfx10Terminator(
                Kind: Gfx10TerminatorKind.Conditional,
                InstructionIndex: 0,
                FallthroughBlock: 1,
                TargetBlock: 1)
            && duplicate.EdgeCount == 1
            && duplicate.GetBranchTargetInstruction(instructionIndex: 0) == 1
            && duplicate.GetInstructionBlock(instructionIndex: 1) == 1
            && duplicate.HasProgramEnd,
            reason: "logical conditional edges retain both roles");

        var direct = Decode(words: [0xBF820001, 0xBF9F0000, 0xBF810000]);

        Require(
            condition: direct.Terminators[index: 0]
            == new Gfx10Terminator(
                Kind: Gfx10TerminatorKind.DirectJump,
                InstructionIndex: 0,
                FallthroughBlock: -1,
                TargetBlock: 1)
            && direct.Terminators[index: 1].Kind == Gfx10TerminatorKind.End,
            reason: "direct and terminal edges");

        var fallthrough = Decode(words: [0xBF840001, 0xBF800000, 0xBF810000]);

        Require(
            condition: fallthrough.Terminators[index: 1]
            == new Gfx10Terminator(
                Kind: Gfx10TerminatorKind.Fallthrough,
                InstructionIndex: 1,
                FallthroughBlock: 2,
                TargetBlock: -1),
            reason: "fallthrough into a separately targeted block");
    }

    private static void VerifyConstantPcArithmetic()
    {
        // GETPC returns 4. Add 12 using inline integer, then carry into high DWORD.
        uint[] inline = [0xBE841F00, 0x80048C04, 0x82058005, 0xBE802004, 0xBF810000];
        var graph = Decode(words: inline);

        Require(
            condition: graph.Terminators[index: 0]
            == new Gfx10Terminator(
                Kind: Gfx10TerminatorKind.ResolvedIndirectJump,
                InstructionIndex: 3,
                FallthroughBlock: -1,
                TargetBlock: 1)
            && graph.IsProvenPcRead(instructionIndex: 0)
            && graph.GetBranchTargetInstruction(instructionIndex: 3) == 4
            && graph.Instructions[index: 3].Target == 16,
            reason: "inline displacement proof");

        inline[1] = 0x8004048C;
        inline[2] = 0x82050580;

        Require(
            condition: Decode(words: inline)
                .Instructions[index: 3].Target
            == 16,
            reason: "commuted low and high addition");

        uint[] highLiteral = [0xBE841F00, 0x80049004, 0x8205FF05, 0, 0xBE802004, 0xBF810000];

        Require(
            condition: Decode(words: highLiteral)
                .Instructions[index: 3].Target
            == 20,
            reason: "high DWORD literal");

        highLiteral[3] = 1;
        RejectLongBranch(words: highLiteral);

        // A register-valued displacement cannot be proven from the adjacent sequence.
        inline[1] = 0x80040604;
        RejectLongBranch(words: inline);
        RejectLongBranch(words: [0xBE802004, 0xBF810000]);
    }

    private static void VerifyBlockLowering()
    {
        uint[] words = [0xBE841F00, 0x80048C04, 0x82058005, 0xBE802004, 0xBF810000];
        var code = MemoryMarshal.AsBytes(span: words.AsSpan());
        var scalar = ScalarFlowCompiler.Lower(code: code);

        var wave = WaveRegisterCompiler.Lower(
            code: code,
            wave64: true,
            vgprs: 2);

        Require(
            condition: scalar.Contains(
                value: "case 0u:",
                comparisonType: StringComparison.Ordinal)
            && !scalar.Contains(
                value: "case 4u:",
                comparisonType: StringComparison.Ordinal)
            && scalar.Contains(
                value: "step+=4u;",
                comparisonType: StringComparison.Ordinal)
            && wave.Contains(
                value: "step+=4u;",
                comparisonType: StringComparison.Ordinal)
            && !wave.Contains(
                value: "(pc==4u)",
                comparisonType: StringComparison.Ordinal),
            reason: "scalar and wave lowering dispatch by basic block");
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

        var graph = Decode(words: subtract);

        Require(
            condition: graph.Instructions[index: 4].Flow == Gfx10Flow.Jump
            && graph.Instructions[index: 4].Target == 0
            && graph.EdgeCount == 3,
            reason: "borrow-propagating long backward branch");

        // Addition with a negative displacement must retain its existing contract.
        uint[] addNegative =
        [
            0xBF840005, 0xBE881F00, 0x8008FF08, 0xFFFFFFF8,
            0x8209C109, 0xBE802008, 0xBF810000
        ];

        Require(
            condition: Decode(words: addNegative)
                .Instructions[index: 4].Target
            == 0,
            reason: "signed add backward branch");

        // Forward target at 20. GETPC at 0 returns 4; add 16.
        uint[] addPositive = [0xBE841F00, 0x8004FF04, 16, 0x82058005, 0xBE802004, 0xBF810000];

        Require(
            condition: Decode(words: addPositive)
                .Instructions[index: 3].Target
            == 20,
            reason: "add forward branch");

        // Reject mixed carry/borrow, wrong high source, wrong destination pair,
        // out-of-range magnitude, non-aligned target and a branch into the sequence.
        foreach ((var index, var word) in new (int, uint)[]
                 {
                     (4, 0x82098009), (4, 0x82898109), (4, 0x828B8009),
                     (3, 0x80000000), (3, 9), (0, 0xBF840003)
                 })
        {
            var invalid = (uint[])subtract.Clone();
            invalid[index] = word;
            RejectLongBranch(words: invalid);
        }
    }

    private static void RejectLongBranch(
        uint[] words)
    {
        try
        {
            _ = Decode(words: words);
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            return;
        }

        throw new InvalidOperationException(message: "Invalid GFX10 long branch was admitted.");
    }

    private static Gfx10BlockGraph Decode(
        uint[] words)
    {
        return Gfx10BlockGraph.Decode(executable: MemoryMarshal.AsBytes(span: words.AsSpan()));
    }

    private static void Reject(
        uint[] words)
    {
        try
        {
            _ = Decode(words: words);
        }
        catch (InvalidDataException)
        {
            return;
        }

        throw new InvalidOperationException(message: "Invalid GFX10 graph was admitted.");
    }

    private static void Require(
        bool condition,
        string reason)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: $"GFX10 graph contract failed: {reason}.");
        }
    }
}
