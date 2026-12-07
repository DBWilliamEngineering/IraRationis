using static IraRationis.Shaders.Native.Constants.Gfx10IntegerVectorEncodingConstants;
using static IraRationis.Shaders.Native.Constants.Gfx10IntegerVectorOpcodeConstants;

namespace IraRationis.Shaders.Native.Semantics;

/// <summary>Modifier-free integer VALU operations with typed operands and explicit EXEC dependence.</summary>
public readonly record struct VectorIntegerInstruction(
    IntegerVectorOperation Operation,
    int Offset,
    int Destination,
    IntegerVectorOperand First,
    IntegerVectorOperand Second,
    IntegerVectorOperand Third,
    int Arity)
{
    private const int RegisterInitializationMaskWidth = IntegerWord32.BitWidth;

    private const uint RegisterInitializationBit = 1U;

    private const uint EmptyRegisterInitializationMask = IntegerWord32.Zero;

    public static bool TryGetOperation(
        Gfx10Encoding encoding,
        int opcode,
        out IntegerVectorOperation operation,
        out int arity)
    {
        var candidate = (encoding, opcode) switch
        {
            (Gfx10Encoding.Vop1, Vop1MoveOpcode) => IntegerVectorOperation.Move,
            (Gfx10Encoding.Vop1, Vop1NotOpcode) => IntegerVectorOperation.Not,
            (Gfx10Encoding.Vop1, Vop1ReverseBitsOpcode) => IntegerVectorOperation.ReverseBits,
            (Gfx10Encoding.Vop2, Vop2SignedMinOpcode) => IntegerVectorOperation.SignedMin,
            (Gfx10Encoding.Vop2, Vop2SignedMaxOpcode) => IntegerVectorOperation.SignedMax,
            (Gfx10Encoding.Vop2, Vop2UnsignedMinOpcode) => IntegerVectorOperation.UnsignedMin,
            (Gfx10Encoding.Vop2, Vop2UnsignedMaxOpcode) => IntegerVectorOperation.UnsignedMax,
            (Gfx10Encoding.Vop2, Vop2ShiftRightOpcode) => IntegerVectorOperation.ShiftRight,
            (Gfx10Encoding.Vop2, Vop2ArithmeticRightOpcode) => IntegerVectorOperation.ArithmeticRight,
            (Gfx10Encoding.Vop2, Vop2ShiftLeftOpcode) => IntegerVectorOperation.ShiftLeft,
            (Gfx10Encoding.Vop2, Vop2AndOpcode) => IntegerVectorOperation.And,
            (Gfx10Encoding.Vop2, Vop2OrOpcode) => IntegerVectorOperation.Or,
            (Gfx10Encoding.Vop2, Vop2XorOpcode) => IntegerVectorOperation.Xor,
            (Gfx10Encoding.Vop2, Vop2XnorOpcode) => IntegerVectorOperation.Xnor,
            (Gfx10Encoding.Vop2, Vop2AddOpcode) => IntegerVectorOperation.Add,
            (Gfx10Encoding.Vop2, Vop2SubtractOpcode) => IntegerVectorOperation.Subtract,
            (Gfx10Encoding.Vop2, Vop2ReverseSubtractOpcode) => IntegerVectorOperation.ReverseSubtract,
            (Gfx10Encoding.Vop3, Vop3MultiplyLowOpcode or Vop3MultiplyLowOpcodeLegacyAlias) => IntegerVectorOperation
                .MultiplyLow,
            (Gfx10Encoding.Vop3, Vop3BitSelectOpcode) => IntegerVectorOperation.BitSelect,
            (Gfx10Encoding.Vop3, Vop3Min3Opcode) => IntegerVectorOperation.Min3,
            (Gfx10Encoding.Vop3, Vop3Max3Opcode) => IntegerVectorOperation.Max3,
            (Gfx10Encoding.Vop3, Vop3Xor3Opcode) => IntegerVectorOperation.Xor3,
            (Gfx10Encoding.Vop3, Vop3ShiftAddOpcode) => IntegerVectorOperation.ShiftAdd,
            (Gfx10Encoding.Vop3, Vop3AddShiftOpcode) => IntegerVectorOperation.AddShift,
            (Gfx10Encoding.Vop3, Vop3ExtractUnsignedOpcode) => IntegerVectorOperation.ExtractUnsigned,
            (Gfx10Encoding.Vop3, Vop3SignedMin3Opcode) => IntegerVectorOperation.SignedMin3,
            (Gfx10Encoding.Vop3, Vop3SignedMax3Opcode) => IntegerVectorOperation.SignedMax3,
            (Gfx10Encoding.Vop3, Vop3SignedMedian3Opcode) => IntegerVectorOperation.SignedMedian3,
            (Gfx10Encoding.Vop3, Vop3UnsignedMedian3Opcode) => IntegerVectorOperation.UnsignedMedian3,
            (Gfx10Encoding.Vop3, Vop3Add3Opcode) => IntegerVectorOperation.Add3,
            (Gfx10Encoding.Vop3, Vop3ShiftOrOpcode) => IntegerVectorOperation.ShiftOr,
            (Gfx10Encoding.Vop3, Vop3AndOrOpcode) => IntegerVectorOperation.AndOr,
            (Gfx10Encoding.Vop3, Vop3Or3Opcode) => IntegerVectorOperation.Or3,
            var _ => (IntegerVectorOperation?)null
        };

        operation = candidate.GetValueOrDefault();

        arity = candidate.HasValue
            ? IntegerVectorOperationInfo.GetArity(operation: operation)
            : IntegerVectorOperationInfo.InvalidArity;

        return arity != IntegerVectorOperationInfo.InvalidArity;
    }

    public static bool TryDecode(
        Gfx10Instruction native,
        int vgprs,
        out VectorIntegerInstruction instruction)
    {
        instruction = default(VectorIntegerInstruction);

        if (vgprs
                is < MinimumVectorRegisters
                or > MaximumVectorRegisters
            || native.Flow != Gfx10Flow.Next
            || !TryGetOperation(
                encoding: native.Encoding,
                opcode: native.Opcode,
                operation: out var operation,
                arity: out var arity))
        {
            return false;
        }

        var vop3 = native.Encoding == Gfx10Encoding.Vop3;

        var destination = (int)(vop3
            ? native.Word0 & VectorRegisterIndexMask
            : (native.Word0 >> Vop12DestinationShift) & VectorRegisterIndexMask);

        if (destination >= vgprs
            || (vop3
                && (native.Bytes != ExtendedInstructionBytes
                    || (native.Word0 & Vop3Word0ModifierMask) != NoModifiers
                    || (native.Word1 & Vop3Word1ModifierMask) != NoModifiers)))
        {
            return false;
        }

        var selector = (vop3
                ? native.Word1
                : native.Word0)
            & OperandSelectorMask;

        if (!vop3
            && native.Bytes
            != (selector == LiteralOperandSelector
                ? ExtendedInstructionBytes
                : ShortInstructionBytes))
        {
            return false;
        }

        if (!TryOperand(
                selector: selector,
                native: native,
                vgprs: vgprs,
                operand: out var first))
        {
            return false;
        }

        IntegerVectorOperand second = default;
        IntegerVectorOperand third = default;

        if (arity >= IntegerVectorOperationInfo.BinaryArity)
        {
            var secondSelector = vop3
                ? (native.Word1 >> SecondOperandShift) & OperandSelectorMask
                : VectorRegisterSelectorBase + ((native.Word0 >> SecondOperandShift) & VectorRegisterIndexMask);

            if (!TryOperand(
                    selector: secondSelector,
                    native: native,
                    vgprs: vgprs,
                    operand: out second))
            {
                return false;
            }
        }

        if (arity == IntegerVectorOperationInfo.TernaryArity
            && !TryOperand(
                selector: (native.Word1 >> ThirdOperandShift) & OperandSelectorMask,
                native: native,
                vgprs: vgprs,
                operand: out third))
        {
            return false;
        }

        instruction =
            new VectorIntegerInstruction(
                Operation: operation,
                Offset: native.Offset,
                Destination: destination,
                First: first,
                Second: second,
                Third: third,
                Arity: arity);

        return true;
    }

    private static bool TryOperand(
        uint selector,
        Gfx10Instruction native,
        int vgprs,
        out IntegerVectorOperand operand)
    {
        operand = default(IntegerVectorOperand);

        switch (selector)
        {
            case < ScalarRegisterSelectorLimit:

                operand =
                    new IntegerVectorOperand(
                        Kind: IntegerVectorOperandKind.ScalarRegister,
                        Value: selector);

                return true;

            case >= VectorRegisterSelectorBase
                when selector - VectorRegisterSelectorBase < (uint)vgprs:

                operand =
                    new IntegerVectorOperand(
                        Kind: IntegerVectorOperandKind.VectorRegister,
                        Value: selector - VectorRegisterSelectorBase);

                return true;

            case >= InlineIntegerSelectorStart and <= InlineIntegerSelectorEnd:

                var integerValue = selector <= InlinePositiveIntegerSelectorEnd
                    ? selector - InlineIntegerSelectorStart
                    : unchecked(InlinePositiveIntegerSelectorEnd - selector);

                operand =
                    new IntegerVectorOperand(
                        Kind: IntegerVectorOperandKind.Constant,
                        Value: integerValue);

                return true;

            case >= InlineFloatSelectorStart and <= InlineFloatSelectorEnd:

                var bits = selector switch
                {
                    InlineFloatPositiveHalf => FloatPositiveHalfBits,
                    InlineFloatNegativeHalf => FloatNegativeHalfBits,
                    InlineFloatPositiveOne => FloatPositiveOneBits,
                    InlineFloatNegativeOne => FloatNegativeOneBits,
                    InlineFloatPositiveTwo => FloatPositiveTwoBits,
                    InlineFloatNegativeTwo => FloatNegativeTwoBits,
                    InlineFloatPositiveFour => FloatPositiveFourBits,
                    InlineFloatNegativeFour => FloatNegativeFourBits,

                    var _ =>
                        throw
                            new InvalidOperationException(
                                message: "Inline float selector range invariant failed.")
                };

                operand =
                    new IntegerVectorOperand(
                        Kind: IntegerVectorOperandKind.Constant,
                        Value: bits);

                return true;

            case LiteralOperandSelector when native.Encoding != Gfx10Encoding.Vop3
                && native.Bytes == ExtendedInstructionBytes:

                operand =
                    new IntegerVectorOperand(
                        Kind: IntegerVectorOperandKind.Constant,
                        Value: native.Word1);

                return true;

            default:

                return false;
        }
    }

    public static uint Evaluate(
        IntegerVectorOperation operation,
        uint a,
        uint b = IntegerWord32.Zero,
        uint c = IntegerWord32.Zero)
    {
        return VectorIntegerEvaluator.Evaluate(
            operation: operation,
            a: a,
            b: b,
            c: c);
    }

    public static string HlslExpression(
        IntegerVectorOperation operation,
        string a,
        string b = VectorIntegerHlslEmitter.ZeroLiteral,
        string c = VectorIntegerHlslEmitter.ZeroLiteral)
    {
        return VectorIntegerHlslEmitter.Emit(
            operation: operation,
            a: a,
            b: b,
            c: c);
    }

    private static bool TryConstant(
        IntegerVectorOperand operand,
        ReadOnlySpan<uint> registers,
        uint initialized,
        ReadOnlySpan<uint> scalar,
        ReadOnlySpan<bool> scalarKnown,
        out uint value)
    {
        value = IntegerWord32.Zero;

        var index = operand.Value;

        switch (operand.Kind)
        {
            case IntegerVectorOperandKind.Constant:

                value = index;

                return true;

            case IntegerVectorOperandKind.ScalarRegister:

                if (index >= (uint)scalar.Length
                    || index >= (uint)scalarKnown.Length
                    || !scalarKnown[index: (int)index])
                {
                    return false;
                }

                value = scalar[index: (int)index];

                return true;

            case IntegerVectorOperandKind.VectorRegister:

                if (index >= (uint)registers.Length
                    || index >= RegisterInitializationMaskWidth
                    || (initialized & (RegisterInitializationBit << (int)index)) == EmptyRegisterInitializationMask)
                {
                    return false;
                }

                value = registers[index: (int)index];

                return true;

            default:

                throw
                    new ArgumentOutOfRangeException(
                        paramName: nameof(operand),
                        actualValue: operand.Kind,
                        message: "Unsupported integer vector operand kind.");
        }
    }

    /// <summary>Fold only proven constant operands, not arbitrary lane-dependent register contents.</summary>
    public bool TryFold(
        ReadOnlySpan<uint> registers,
        uint initialized,
        out uint result)
    {
        return TryFold(
            registers: registers,
            initialized: initialized,
            scalar: default(ReadOnlySpan<uint>),
            scalarKnown: default(ReadOnlySpan<bool>),
            result: out result);
    }

    public bool TryFold(
        ReadOnlySpan<uint> registers,
        uint initialized,
        ReadOnlySpan<uint> scalar,
        ReadOnlySpan<bool> scalarKnown,
        out uint result)
    {
        result = IntegerWord32.Zero;

        var b = IntegerWord32.Zero;
        var c = IntegerWord32.Zero;

        var expectedArity =
            IntegerVectorOperationInfo.GetArity(operation: Operation);

        if (expectedArity == IntegerVectorOperationInfo.InvalidArity
            || Arity != expectedArity
            || !TryConstant(
                operand: First,
                registers: registers,
                initialized: initialized,
                scalar: scalar,
                scalarKnown: scalarKnown,
                value: out var a)
            || (Arity >= IntegerVectorOperationInfo.BinaryArity
                && !TryConstant(
                    operand: Second,
                    registers: registers,
                    initialized: initialized,
                    scalar: scalar,
                    scalarKnown: scalarKnown,
                    value: out b))
            || (Arity == IntegerVectorOperationInfo.TernaryArity
                && !TryConstant(
                    operand: Third,
                    registers: registers,
                    initialized: initialized,
                    scalar: scalar,
                    scalarKnown: scalarKnown,
                    value: out c)))
        {
            return false;
        }

        result = Evaluate(
            operation: Operation,
            a: a,
            b: b,
            c: c);

        return true;
    }

    internal static void VerifyContracts()
    {
        VectorIntegerOperationContracts.Verify();
        VerifyOperandContracts();
        VerifyVectorRegisterContracts();
    }

    private static void VerifyOperandContracts()
    {
        const int instructionOffset = 0;
        const int noBranchTarget = -1;
        const int fixtureVgprCount = 2;
        const uint moveInlineSevenWord = 0x7E000287U;
        const uint inlineSeven = 7U;
        const uint registerFixtureValue = 42U;
        const uint dppSelector = 0xFAU;

        var move = new Gfx10Instruction(
            Offset: instructionOffset,
            Bytes: ShortInstructionBytes,
            Encoding: Gfx10Encoding.Vop1,
            Opcode: Vop1MoveOpcode,
            Word0: moveInlineSevenWord,
            Word1: IntegerWord32.Zero,
            Flow: Gfx10Flow.Next,
            Target: noBranchTarget);

        if (!TryDecode(
                native: move,
                vgprs: fixtureVgprCount,
                instruction: out var ir)
            || !ir.TryFold(
                registers: [],
                initialized: EmptyRegisterInitializationMask,
                result: out var result)
            || result != inlineSeven)
        {
            throw
                new InvalidOperationException(
                    message: "Integer vector inline operand contract failed.");
        }

        var dependent = move with { Word0 = (move.Word0 & ~OperandSelectorMask) | VectorRegisterSelectorBase };

        if (!TryDecode(
                native: dependent,
                vgprs: fixtureVgprCount,
                instruction: out ir)
            || ir.TryFold(
                registers: [registerFixtureValue],
                initialized: EmptyRegisterInitializationMask,
                result: out var _)
            || !ir.TryFold(
                registers: [registerFixtureValue],
                initialized: RegisterInitializationBit,
                result: out result)
            || result != registerFixtureValue)
        {
            throw
                new InvalidOperationException(
                    message: "Integer vector definedness contract failed.");
        }

        if (TryDecode(
                native: move with
                {
                    Word0 = (move.Word0 & ~OperandSelectorMask) | dppSelector, Bytes = ExtendedInstructionBytes
                },
                vgprs: fixtureVgprCount,
                instruction: out var _))
        {
            throw
                new InvalidOperationException(
                    message: "DPP encoding admitted as integer ALU.");
        }

        var negativeFour =
            move with
            {
                Word0 = (move.Word0 & ~OperandSelectorMask) | InlineFloatNegativeFour
            };

        if (!TryDecode(
                native: negativeFour,
                vgprs: fixtureVgprCount,
                instruction: out ir)
            || !ir.TryFold(
                registers: [],
                initialized: EmptyRegisterInitializationMask,
                result: out result)
            || result != FloatNegativeFourBits)
        {
            throw
                new InvalidOperationException(
                    message: "Integer vector inline negative four contract failed.");
        }
    }

    private static void VerifyVectorRegisterContracts()
    {
        const int lastSupportedRegister = RegisterInitializationMaskWidth - MinimumVectorRegisters;
        const int firstUnsupportedRegister = RegisterInitializationMaskWidth;
        const uint supportedRegisterValue = 128U;
        const uint unsupportedRegisterValue = 256U;
        const uint supportedRegisterMask = RegisterInitializationBit << lastSupportedRegister;
        const uint allRegistersInitialized = uint.MaxValue;

        Span<uint> registers = stackalloc uint[MaximumVectorRegisters];

        registers.Clear();
        registers[index: lastSupportedRegister] = supportedRegisterValue;
        registers[index: firstUnsupportedRegister] = unsupportedRegisterValue;

        var supported =
            new IntegerVectorOperand(
                Kind: IntegerVectorOperandKind.VectorRegister,
                Value: lastSupportedRegister);

        var unsupported =
            new IntegerVectorOperand(
                Kind: IntegerVectorOperandKind.VectorRegister,
                Value: firstUnsupportedRegister);

        if (!TryConstant(
                operand: supported,
                registers: registers,
                initialized: supportedRegisterMask,
                scalar: default(ReadOnlySpan<uint>),
                scalarKnown: default(ReadOnlySpan<bool>),
                value: out var value)
            || value != supportedRegisterValue
            || TryConstant(
                operand: supported,
                registers: registers,
                initialized: EmptyRegisterInitializationMask,
                scalar: default(ReadOnlySpan<uint>),
                scalarKnown: default(ReadOnlySpan<bool>),
                value: out var _)
            || TryConstant(
                operand: unsupported,
                registers: registers,
                initialized: allRegistersInitialized,
                scalar: default(ReadOnlySpan<uint>),
                scalarKnown: default(ReadOnlySpan<bool>),
                value: out var _))
        {
            throw
                new InvalidOperationException(
                    message: "Integer vector register mask boundary contract failed.");
        }
    }
}
