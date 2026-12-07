using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Constants;

using EncodingConstants =
    IraRationis.Shaders.Native.Constants.Gfx10ScalarEncodingConstants;
using OperandConstants =
    IraRationis.Shaders.Native.Constants.Gfx10OperandConstants;
using OpsConstants =
    IraRationis.Shaders.Native.Constants.Gfx10ScalarOpcodeConstants;

namespace IraRationis.Shaders.Native.Semantics;

/// <summary>
/// A closed scalar constant evaluation contract. Only callers proving SCC dead
/// may use this result without separately evaluating SCC. No memory, special
/// registers, unknown values, branches, or conditional instructions are admitted.
/// </summary>
internal static class ScalarConstantInstruction
{
    /// <summary>
    /// Maximum scalar register index admitted by the current
    /// constant propagation implementation.
    /// </summary>
    private const uint MaximumFoldableScalarRegisterIndex =
        100U;

    internal static bool IsSupported(Gfx10Instruction instruction)
    {
        return instruction.Encoding switch
        {
            // Single-operand scalar instructions

            Gfx10Encoding.Sop1 => instruction.Opcode
                is OpsConstants.Sop1MoveB32Opcode
                or OpsConstants.Sop1NotB32Opcode,

            // Immediate scalar instructions

            Gfx10Encoding.Sopk =>
                instruction.Opcode ==
                OpsConstants.SopkMoveI32Opcode,

            // Dual-operand scalar instructions
            Gfx10Encoding.Sop2 => instruction.Opcode

                // Integer Arithmetic
                is OpsConstants.Sop2AddU32Opcode
                or OpsConstants.Sop2SubtractU32Opcode
                or OpsConstants.Sop2AddI32Opcode
                or OpsConstants.Sop2SubtractI32Opcode
                or OpsConstants.Sop2MultiplyI32Opcode

                // Integer Selection
                or OpsConstants.Sop2MinI32Opcode
                or OpsConstants.Sop2MinU32Opcode
                or OpsConstants.Sop2MaxI32Opcode
                or OpsConstants.Sop2MaxU32Opcode

                // Bitwise Logical Operations
                or OpsConstants.Sop2AndB32Opcode
                or OpsConstants.Sop2OrB32Opcode
                or OpsConstants.Sop2XorB32Opcode
                or OpsConstants.Sop2AndNotB32Opcode
                or OpsConstants.Sop2OrNotB32Opcode
                or OpsConstants.Sop2NandB32Opcode
                or OpsConstants.Sop2NorB32Opcode
                or OpsConstants.Sop2XnorB32Opcode

                // Bit Shifts
                or OpsConstants.Sop2LogicalShiftLeftB32Opcode
                or OpsConstants.Sop2LogicalShiftRightB32Opcode
                or OpsConstants.Sop2ArithmeticShiftRightI32Opcode,

            var _ => false
        };
    }

    internal static bool TryFold(
    Gfx10Instruction instruction,
    ReadOnlySpan<uint> registers,
    ReadOnlySpan<bool> known,
    out uint destination,
    out uint result)
    {
        // Decode Destination Register

        destination =
            (instruction.Word0
                >> EncodingConstants.ScalarDestinationShift)
            & EncodingConstants.ScalarDestinationRegisterMask;

        result = IntegerWord32.Zero;

        // Validate Instruction and Destination

        if (!IsSupported(instruction: instruction)
            || destination >= (uint)registers.Length
            || destination >= (uint)known.Length
            || destination > MaximumFoldableScalarRegisterIndex)
        {
            return false;
        }

        // Immediate Scalar Instructions
        if (instruction.Encoding == Gfx10Encoding.Sopk)
        {
            if (instruction.Bytes
                != EncodingConstants.BaseInstructionBytes)
            {
                return false;
            }

            var immediate =
                instruction.Word0
                & EncodingConstants.ScalarImmediateMask;

            result = unchecked((uint)(short)immediate);

            return true;
        }

        // Decode Source Operand Selectors
        var firstSelector =
            instruction.Word0
            & EncodingConstants.ScalarSourceSelectorMask;

        var secondSelector =
            (instruction.Word0
                >> EncodingConstants.ScalarSecondSourceShift)
            & EncodingConstants.ScalarSourceSelectorMask;

        // Resolve Literal Instruction Encoding
        var hasLiteralOperand =
            firstSelector == OperandConstants.LiteralOperandSelector
            || (instruction.Encoding == Gfx10Encoding.Sop2
                && secondSelector
                    == OperandConstants.LiteralOperandSelector);

        var expectedInstructionBytes = hasLiteralOperand
            ? EncodingConstants.LiteralInstructionBytes
            : EncodingConstants.BaseInstructionBytes;

        // Validate Instruction Width and First Operand
        if (instruction.Bytes != expectedInstructionBytes
            || !TryRead(
                selector: firstSelector,
                literal: instruction.Word1,
                registers: registers,
                known: known,
                value: out var left))
        {
            return false;
        }

        // Single-Operand Scalar Instructions
        if (instruction.Encoding == Gfx10Encoding.Sop1)
        {
            result = instruction.Opcode switch
            {
                OpsConstants.Sop1MoveB32Opcode =>
                    left,

                OpsConstants.Sop1NotB32Opcode =>
                    ~left,

                var _ => throw new ArgumentOutOfRangeException(
                    paramName: nameof(instruction),
                    actualValue: instruction.Opcode,
                    message: "Unsupported SOP1 constant operation.")
            };

            return true;
        }

        // Resolve Second Operand
        if (!TryRead(
                selector: secondSelector,
                literal: instruction.Word1,
                registers: registers,
                known: known,
                value: out var right))
        {
            return false;
        }

        // Dual-Operand Scalar Evaluation
        result = EvaluateBinary(
            opcode: instruction.Opcode,
            left: left,
            right: right);

        return true;
    }

    private static bool TryRead(
        uint selector,
        uint literal,
        ReadOnlySpan<uint> registers,
        ReadOnlySpan<bool> known,
        out uint value)
    {
        value = IntegerWord32.Zero;

        switch (selector)
        {
            // Known Scalar Register
            case <= MaximumFoldableScalarRegisterIndex
                when selector < (uint)registers.Length
                && selector < (uint)known.Length
                && known[index: (int)selector]:

                value = registers[index: (int)selector];

                return true;

            // Positive Inline Integer Constants and Zero
            case >= OperandConstants.InlineIntegerZeroSelector
                and <= OperandConstants.InlinePositiveIntegerSelectorEnd:

                value =
                    selector
                    - OperandConstants.InlineIntegerZeroSelector;

                return true;

            // Negative Inline Integer Constants
            case >= OperandConstants.InlineNegativeIntegerSelectorStart
                and <= OperandConstants.InlineNegativeIntegerSelectorEnd:

                value = unchecked(
                    OperandConstants.InlinePositiveIntegerSelectorEnd
                    - selector);

                return true;

            // Extended Literal Operand
            case OperandConstants.LiteralOperandSelector:

                value = literal;

                return true;

            // Unsupported or Undefined Operand
            default:
                return false;
        }
    }

    private static uint EvaluateBinary(
        int opcode,
        uint left,
        uint right)
    {
        unchecked
        {
            return opcode switch
            {
                // Integer Arithmetic
                OpsConstants.Sop2AddU32Opcode
                    or OpsConstants.Sop2AddI32Opcode =>
                        left + right,

                OpsConstants.Sop2SubtractU32Opcode
                    or OpsConstants.Sop2SubtractI32Opcode =>
                        left - right,

                OpsConstants.Sop2MultiplyI32Opcode =>
                    left * right,

                // Signed Integer Selection
                OpsConstants.Sop2MinI32Opcode =>
                    (uint)Math.Min(
                        val1: (int)left,
                        val2: (int)right),

                OpsConstants.Sop2MaxI32Opcode =>
                    (uint)Math.Max(
                        val1: (int)left,
                        val2: (int)right),

                // Unsigned Integer Selection
                OpsConstants.Sop2MinU32Opcode =>
                    Math.Min(
                        val1: left,
                        val2: right),

                OpsConstants.Sop2MaxU32Opcode =>
                    Math.Max(
                        val1: left,
                        val2: right),

                // Bitwise Logical Operations
                OpsConstants.Sop2AndB32Opcode =>
                    left & right,
                OpsConstants.Sop2OrB32Opcode =>
                    left | right,
                OpsConstants.Sop2XorB32Opcode =>
                    left ^ right,
                OpsConstants.Sop2AndNotB32Opcode =>
                    left & ~right,
                OpsConstants.Sop2OrNotB32Opcode =>
                    left | ~right,
                OpsConstants.Sop2NandB32Opcode =>
                    ~(left & right),
                OpsConstants.Sop2NorB32Opcode =>
                    ~(left | right),
                OpsConstants.Sop2XnorB32Opcode =>
                    ~(left ^ right),

                // Logical Bit Shifts
                OpsConstants.Sop2LogicalShiftLeftB32Opcode =>
                    left << (int)(
                        right & IntegerWord32.ShiftCountMask),

                OpsConstants.Sop2LogicalShiftRightB32Opcode =>
                    left >> (int)(
                        right & IntegerWord32.ShiftCountMask),

                // Arithmetic Bit Shifts

                OpsConstants.Sop2ArithmeticShiftRightI32Opcode =>
                    (uint)((int)left >> (int)(right & IntegerWord32.ShiftCountMask)),

                // Unsupported Operation
                var _ => throw new ArgumentOutOfRangeException(
                    paramName: nameof(opcode),
                    actualValue: opcode,
                    message: "Unsupported scalar integer operation.")
            };
        }
    }
}
