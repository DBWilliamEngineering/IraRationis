using System.Text;
using EncodingConstants = IraRationis.Shaders.Native.Constants.Gfx10ScalarEncodingConstants;
using OperandConstants = IraRationis.Shaders.Native.Constants.Gfx10OperandConstants;
using OpsConstants = IraRationis.Shaders.Native.Constants.Gfx10ScalarOpcodeConstants;

namespace IraRationis.Shaders.Native.Semantics;

/// <summary>Typed, bit-exact scalar mask IR. No stage IO or helper-lane policy is implied.</summary>
public readonly record struct ScalarMaskInstruction(
    ScalarMaskOperation Operation,
    int Offset,
    int Next,
    ScalarMaskOperand Source,
    ScalarMaskOperand Destination)
{
    public bool IsPair
    {
        get
        {
            return Operation == ScalarMaskOperation.WholeQuad64;
        }
    }

    public static bool IsOpcode(
        Gfx10Instruction instruction)
    {
        return instruction is
        {
            Encoding: Gfx10Encoding.Sop1,
            Opcode: OpsConstants.Sop1WholeQuadB32Opcode
            or OpsConstants.Sop1WholeQuadB64Opcode
        };
    }

    public static bool TryDecode(
        Gfx10Instruction native,
        out ScalarMaskInstruction result)
    {
        result = default(ScalarMaskInstruction);

        if (!IsOpcode(instruction: native) || native.Flow != Gfx10Flow.Next)
        {
            return false;
        }

        var pair = native.Opcode == OpsConstants.Sop1WholeQuadB64Opcode;
        var sourceSelector = (int)(native.Word0 & EncodingConstants.ScalarSourceSelectorMask);

        var destinationSelector = (int)((native.Word0 >> EncodingConstants.ScalarDestinationShift)
            & EncodingConstants.ScalarDestinationRegisterMask);

        var hasLiteralOperand = sourceSelector == OperandConstants.LiteralOperandSelector;

        var expectedInstructionBytes = hasLiteralOperand
            ? EncodingConstants.LiteralInstructionBytes
            : EncodingConstants.BaseInstructionBytes;

        if (native.Bytes != expectedInstructionBytes
            || (pair && hasLiteralOperand)
            || !ScalarMaskRegisterInfo.IsRegister(
                selector: destinationSelector,
                pair: pair)
            || !TryDecodeSource(
                selector: sourceSelector,
                pair: pair,
                literal: native.Word1,
                operand: out var input))
        {
            return false;
        }

        result = new ScalarMaskInstruction(
            Operation: pair
                ? ScalarMaskOperation.WholeQuad64
                : ScalarMaskOperation.WholeQuad32,
            Offset: native.Offset,
            Next: native.Next,
            Source: input,
            Destination: new ScalarMaskOperand(
                Kind: pair
                    ? ScalarMaskOperandKind.RegisterPair
                    : ScalarMaskOperandKind.Register,
                Selector: destinationSelector,
                Bits: QuadMaskOperations.EmptyMask));

        return true;
    }

    private static bool TryDecodeSource(
        int selector,
        bool pair,
        uint literal,
        out ScalarMaskOperand operand)
    {
        operand = default(ScalarMaskOperand);

        if (ScalarMaskRegisterInfo.IsRegister(
                selector: selector,
                pair: pair))
        {
            operand = new ScalarMaskOperand(
                Kind: pair
                    ? ScalarMaskOperandKind.RegisterPair
                    : ScalarMaskOperandKind.Register,
                Selector: selector,
                Bits: QuadMaskOperations.EmptyMask);

            return true;
        }

        switch ((uint)selector)
        {
            case >= OperandConstants.InlineIntegerZeroSelector
                and <= OperandConstants.InlinePositiveIntegerSelectorEnd:

                operand = new ScalarMaskOperand(
                    Kind: ScalarMaskOperandKind.InlineInteger,
                    Selector: selector,
                    Bits: (uint)selector - OperandConstants.InlineIntegerZeroSelector);

                return true;

            case >= OperandConstants.InlineNegativeIntegerSelectorStart
                and <= OperandConstants.InlineNegativeIntegerSelectorEnd:

                var signedValue = OperandConstants.InlinePositiveIntegerSelectorEnd - selector;

                operand = new ScalarMaskOperand(
                    Kind: ScalarMaskOperandKind.InlineInteger,
                    Selector: selector,
                    Bits: pair
                        ? unchecked((ulong)signedValue)
                        : unchecked((uint)signedValue));

                return true;

            case OperandConstants.LiteralOperandSelector when !pair:

                operand = new ScalarMaskOperand(
                    Kind: ScalarMaskOperandKind.Literal32,
                    Selector: selector,
                    Bits: literal);

                return true;

            default:

                return false;
        }
    }

    public static uint ExpandQuads(
        uint mask)
    {
        return QuadMaskOperations.Expand(mask: mask);
    }

    public ulong Evaluate(
        ulong operand)
    {
        return IsPair
            ? QuadMaskOperations.Expand(mask: operand)
            : QuadMaskOperations.Expand(mask: unchecked((uint)operand));
    }

    public static string HlslExpand(
        string operand)
    {
        return ScalarMaskHlslEmitter.ExpandExpression(operand: operand);
    }

    internal bool TryEmit(
        StringBuilder source,
        bool logicalWave,
        int lanes)
    {
        return ScalarMaskHlslEmitter.TryEmit(
            instruction: this,
            source: source,
            logicalWave: logicalWave,
            lanes: lanes);
    }

    internal static void VerifyContracts()
    {
        ScalarMaskContracts.Verify();
    }
}
