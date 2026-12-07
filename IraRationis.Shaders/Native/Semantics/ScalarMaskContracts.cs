using System.Text;
using EncodingConstants = IraRationis.Shaders.Native.Constants.Gfx10ScalarEncodingConstants;
using OperandConstants = IraRationis.Shaders.Native.Constants.Gfx10OperandConstants;
using OpsConstants = IraRationis.Shaders.Native.Constants.Gfx10ScalarOpcodeConstants;
using Registers = IraRationis.Shaders.Native.Semantics.ScalarMaskRegisterInfo;
using Masks = IraRationis.Shaders.Native.Semantics.QuadMaskOperations;

namespace IraRationis.Shaders.Native.Semantics;

internal static class ScalarMaskContracts
{
    private const uint Sop1Encoding = 0xBE800000U;

    private const int Sop1OpcodeShift = 8;

    private const int FixtureOffset = 0;

    private const int NoBranchTarget = -1;

    private const int FirstPair = Registers.FirstOrdinaryRegister;

    private const int SecondPair = FirstPair + Registers.RegisterPairWidth;

    private const int MisalignedPair = FirstPair + Registers.HighWordRegisterOffset;

    private const int LastOrdinaryPair = Registers.OrdinaryRegisterLimit - Registers.RegisterPairWidth;

    private const int LastOrdinaryRegister = Registers.OrdinaryRegisterLimit - 1;

    private const int FirstExcludedRegister = Registers.OrdinaryRegisterLimit;

    private const int NegativeOneSelector = (int)OperandConstants.InlineNegativeIntegerSelectorStart;

    private const int LiteralSelector = (int)OperandConstants.LiteralOperandSelector;

    private const uint LiteralFixture = 0x80000001U;

    private const ulong PairFixture = 0x8000000100000080UL;

    private const ulong ExpectedPair = 0xF000000F000000F0UL;

    private const ulong UpperHalfFixture = 0x8000000000000000UL;

    private const ulong ExpectedUpperHalf = 0xF000000000000000UL;

    private const int InvalidInstructionBytes = EncodingConstants.BaseInstructionBytes + 1;

    internal static void Verify()
    {
        VerifyExpansion();
        VerifyDecode();
        VerifyLowering();
    }

    private static void VerifyExpansion()
    {
        for (var nibble = IntegerWord32.Zero; nibble <= Masks.QuadBits; nibble++)
        {
            for (var position = FixtureOffset; position < Masks.Wave64LaneCount; position += Masks.QuadWidth)
            {
                var expected = (nibble == IntegerWord32.Zero
                        ? Masks.EmptyMask
                        : Masks.QuadBits)
                    << position;

                var expanded = Masks.Expand(mask: (ulong)nibble << position);

                Require(
                    condition: expanded == expected,
                    message: "Whole-quad 64-bit expansion mismatch.");

                if (position < Masks.Wave32LaneCount)
                {
                    Require(
                        condition: ScalarMaskInstruction.ExpandQuads(mask: nibble << position) == (uint)expected,
                        message: "Whole-quad 32-bit expansion mismatch.");
                }
            }
        }

        Require(
            condition: Masks.Expand(mask: PairFixture) == ExpectedPair,
            message: "Mixed-half mask mismatch.");

        Require(
            condition: Masks.Expand(mask: UpperHalfFixture) == ExpectedUpperHalf,
            message: "Upper-half mask mismatch.");

        Require(
            condition: Masks.Expand(mask: ulong.MaxValue) == ulong.MaxValue,
            message: "Full 64-bit mask mismatch.");

        Require(
            condition: Masks.Expand(mask: uint.MaxValue) == uint.MaxValue,
            message: "Full 32-bit mask mismatch.");
    }

    private static void VerifyDecode()
    {
        var pair =
            CreateInstruction(
                opcode: OpsConstants.Sop1WholeQuadB64Opcode,
                destination: FirstPair,
                selector: SecondPair);

        var single =
            CreateInstruction(
                opcode: OpsConstants.Sop1WholeQuadB32Opcode,
                destination: LastOrdinaryRegister,
                selector: LastOrdinaryRegister);

        Require(
            condition: ScalarMaskInstruction.TryDecode(
                native: pair,
                result: out var decoded)
            && decoded.IsPair
            && decoded.Evaluate(operand: PairFixture) == ExpectedPair,
            message: "Whole-quad pair contract failed.");

        Require(
            condition: ScalarMaskInstruction.TryDecode(
                native: single,
                result: out var singleDecoded)
            && !singleDecoded.IsPair
            && singleDecoded.Evaluate(operand: UpperHalfFixture) == Masks.EmptyMask,
            message: "Whole-quad single-word contract failed.");

        Require(
            condition: ScalarMaskInstruction.TryDecode(
                native: CreateInstruction(
                    opcode: OpsConstants.Sop1WholeQuadB64Opcode,
                    destination: LastOrdinaryPair,
                    selector: LastOrdinaryPair),
                result: out var _),
            message: "Last admitted ordinary pair rejected.");

        Require(
            condition: !ScalarMaskInstruction.TryDecode(
                native: CreateInstruction(
                    opcode: OpsConstants.Sop1WholeQuadB64Opcode,
                    destination: MisalignedPair,
                    selector: SecondPair),
                result: out var _),
            message: "Misaligned destination pair admitted.");

        Require(
            condition: !ScalarMaskInstruction.TryDecode(
                native: CreateInstruction(
                    opcode: OpsConstants.Sop1WholeQuadB64Opcode,
                    destination: FirstPair,
                    selector: MisalignedPair),
                result: out var _),
            message: "Misaligned source pair admitted.");

        Require(
            condition: !ScalarMaskInstruction.TryDecode(
                native: CreateInstruction(
                    opcode: OpsConstants.Sop1WholeQuadB32Opcode,
                    destination: FirstExcludedRegister,
                    selector: SecondPair),
                result: out var _),
            message: "Excluded destination register admitted.");

        Require(
            condition: !ScalarMaskInstruction.TryDecode(
                native: pair with { Bytes = EncodingConstants.LiteralInstructionBytes },
                result: out var _),
            message: "Nonliteral extended instruction admitted.");

        Require(
            condition: !ScalarMaskInstruction.TryDecode(
                native: single with { Bytes = InvalidInstructionBytes },
                result: out var _),
            message: "Malformed instruction width admitted.");

        var literal =
            CreateInstruction(
                opcode: OpsConstants.Sop1WholeQuadB32Opcode,
                destination: FirstPair,
                selector: LiteralSelector,
                bytes: EncodingConstants.LiteralInstructionBytes,
                literal: LiteralFixture);

        Require(
            condition: ScalarMaskInstruction.TryDecode(
                native: literal,
                result: out var literalDecoded)
            && literalDecoded.Source.Kind == ScalarMaskOperandKind.Literal32
            && literalDecoded.Source.Bits == LiteralFixture,
            message: "32-bit literal contract failed.");

        Require(
            condition: !ScalarMaskInstruction.TryDecode(
                native: literal with { Bytes = EncodingConstants.BaseInstructionBytes },
                result: out var _),
            message: "Missing literal word admitted.");

        Require(
            condition: !ScalarMaskInstruction.TryDecode(
                native: CreateInstruction(
                    opcode: OpsConstants.Sop1WholeQuadB64Opcode,
                    destination: FirstPair,
                    selector: LiteralSelector,
                    bytes: EncodingConstants.LiteralInstructionBytes,
                    literal: LiteralFixture),
                result: out var _),
            message: "Unadmitted 64-bit literal form accepted.");

        var negativePair =
            CreateInstruction(
                opcode: OpsConstants.Sop1WholeQuadB64Opcode,
                destination: FirstPair,
                selector: NegativeOneSelector);

        var negativeSingle =
            CreateInstruction(
                opcode: OpsConstants.Sop1WholeQuadB32Opcode,
                destination: FirstPair,
                selector: NegativeOneSelector);

        Require(
            condition: ScalarMaskInstruction.TryDecode(
                native: negativePair,
                result: out var pairConstant)
            && pairConstant.Source.Bits == ulong.MaxValue,
            message: "64-bit inline sign extension failed.");

        Require(
            condition: ScalarMaskInstruction.TryDecode(
                native: negativeSingle,
                result: out var singleConstant)
            && singleConstant.Source.Bits == uint.MaxValue,
            message: "32-bit inline sign extension failed.");
    }

    private static void VerifyLowering()
    {
        var native =
            CreateInstruction(
                opcode: OpsConstants.Sop1WholeQuadB64Opcode,
                destination: Registers.ExecLowSelector,
                selector: Registers.ExecLowSelector);

        Require(
            condition: ScalarMaskInstruction.TryDecode(
                native: native,
                result: out var instruction),
            message: "EXEC pair decoding failed.");

        var output = new StringBuilder();

        Require(
            condition: instruction.TryEmit(
                source: output,
                logicalWave: true,
                lanes: Masks.Wave64LaneCount),
            message: "Wave64 lowering failed.");

        var hlsl = output.ToString();

        var readHigh =
            hlsl.IndexOf(
                value: "uint maskHi=execMask.y;",
                comparisonType: StringComparison.Ordinal);

        var writeLow =
            hlsl.IndexOf(
                value: "execMask.x=expandedLo;",
                comparisonType: StringComparison.Ordinal);

        Require(
            condition: readHigh >= FixtureOffset && writeLow > readHigh,
            message: "Overlapping source was not snapshotted.");

        Require(
            condition: hlsl.Contains(
                value: "scc=(expandedLo|expandedHi)!=0u?1u:0u;",
                comparisonType: StringComparison.Ordinal),
            message: "Pair SCC update missing.");

        Require(
            condition: hlsl.Contains(
                value: LogicalExecLowering.RefreshActive,
                comparisonType: StringComparison.Ordinal),
            message: "EXEC active-state refresh missing.");

        var refused = new StringBuilder();

        Require(
            condition: !instruction.TryEmit(
                source: refused,
                logicalWave: true,
                lanes: Masks.Wave32LaneCount)
            && refused.Length == FixtureOffset,
            message: "Wave32 pair refusal failed.");

        Require(
            condition: !instruction.TryEmit(
                source: refused,
                logicalWave: false,
                lanes: Masks.Wave64LaneCount)
            && refused.Length == FixtureOffset,
            message: "Scalar-only special register refusal failed.");
    }

    private static Gfx10Instruction CreateInstruction(
        int opcode,
        int destination,
        int selector,
        int bytes = EncodingConstants.BaseInstructionBytes,
        uint literal = IntegerWord32.Zero)
    {
        var word = Sop1Encoding
            | ((uint)destination << EncodingConstants.ScalarDestinationShift)
            | ((uint)opcode << Sop1OpcodeShift)
            | (uint)selector;

        return
            new Gfx10Instruction(
                Offset: FixtureOffset,
                Bytes: bytes,
                Encoding: Gfx10Encoding.Sop1,
                Opcode: opcode,
                Word0: word,
                Word1: literal,
                Flow: Gfx10Flow.Next,
                Target: NoBranchTarget);
    }

    private static void Require(
        bool condition,
        string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: message);
        }
    }
}
