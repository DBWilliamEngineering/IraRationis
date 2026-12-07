using static IraRationis.Shaders.Native.Constants.Gfx10IntegerVectorEncodingConstants;
using static IraRationis.Shaders.Native.Constants.Gfx10IntegerVectorOpcodeConstants;

namespace IraRationis.Shaders.Native.Semantics;

internal static class ExtendedVectorContracts
{
    private const uint Vop3Encoding = 0xD4000000U;

    private const int OpcodeShift = 16;

    private const uint ModifierFlag = 0x100U;

    private const int Destination = 3;

    private const int RegisterCount = Destination + 1;

    private const uint KnownSources = 0b111U;

    private const uint MissingThird = 0b011U;

    private const int NoTarget = -1;

    private const int ControlLimit = IntegerWord32.BitWidth * 2;

    internal static void Verify()
    {
        VerifyDecodeAndFold();
        VerifyExtraction();
        VerifyMedian();
    }

    private static void VerifyDecodeAndFold()
    {
        ReadOnlySpan<(int Opcode, IntegerVectorOperation Operation, uint Expected)> cases =
        [
            (Vop3Add3Opcode, IntegerVectorOperation.Add3, 9U),
            (Vop3SignedMin3Opcode, IntegerVectorOperation.SignedMin3, 2U),
            (Vop3SignedMax3Opcode, IntegerVectorOperation.SignedMax3, 4U),
            (Vop3SignedMedian3Opcode, IntegerVectorOperation.SignedMedian3, 3U),
            (Vop3UnsignedMedian3Opcode, IntegerVectorOperation.UnsignedMedian3, 3U),
            (Vop3ShiftOrOpcode, IntegerVectorOperation.ShiftOr, 12U),
            (Vop3AndOrOpcode, IntegerVectorOperation.AndOr, 6U),
            (Vop3Or3Opcode, IntegerVectorOperation.Or3, 7U),
            (Vop3ExtractUnsignedOpcode, IntegerVectorOperation.ExtractUnsigned, 0U)
        ];

        ReadOnlySpan<uint> registers = [3U, 2U, 4U, uint.MaxValue];

        foreach (var test in cases)
        {
            var native = new Gfx10Instruction(
                Offset: 0,
                Bytes: ExtendedInstructionBytes,
                Encoding: Gfx10Encoding.Vop3,
                Opcode: test.Opcode,
                Word0: Vop3Encoding | ((uint)test.Opcode << OpcodeShift) | Destination,
                Word1: VectorRegisterSelectorBase
                | ((VectorRegisterSelectorBase + 1U) << SecondOperandShift)
                | ((VectorRegisterSelectorBase + 2U) << ThirdOperandShift),
                Flow: Gfx10Flow.Next,
                Target: NoTarget);

            if (!VectorIntegerInstruction.TryDecode(
                    native: native,
                    vgprs: RegisterCount,
                    instruction: out var decoded)
                || decoded.Operation != test.Operation
                || decoded.Arity != IntegerVectorOperationInfo.TernaryArity
                || decoded.Destination != Destination
                || !decoded.TryFold(
                    registers: registers,
                    initialized: KnownSources,
                    result: out var folded)
                || folded != test.Expected
                || decoded.TryFold(
                    registers: registers,
                    initialized: MissingThird,
                    result: out var _))
            {
                throw new InvalidDataException(message: $"Extended VALU contract failed: {test.Operation}.");
            }

            if (VectorIntegerInstruction.TryDecode(
                    native: native with { Word0 = native.Word0 | ModifierFlag },
                    vgprs: RegisterCount,
                    instruction: out var _)
                || VectorIntegerInstruction.TryDecode(
                    native: native with { Bytes = ShortInstructionBytes },
                    vgprs: RegisterCount,
                    instruction: out var _)
                || VectorIntegerInstruction.TryDecode(
                    native: native,
                    vgprs: Destination,
                    instruction: out var _)
                || VectorIntegerInstruction.TryDecode(
                    native: native with { Word1 = (native.Word1 & ~OperandSelectorMask) | LiteralOperandSelector },
                    vgprs: RegisterCount,
                    instruction: out var _))
            {
                throw new InvalidDataException(message: $"Invalid VALU encoding admitted: {test.Operation}.");
            }
        }
    }

    private static void VerifyExtraction()
    {
        ReadOnlySpan<uint> words = [0U, uint.MaxValue, 0x80000000U, 0xAAAAAAAAU, 0x12345678U];

        foreach (var word in words)
        {
            for (var offset = 0; offset < ControlLimit; offset++)
            {
                for (var width = 0; width < ControlLimit; width++)
                {
                    var start = offset & IntegerWord32.ShiftCountMask;
                    var count = width & IntegerWord32.ShiftCountMask;
                    var expected = IntegerWord32.Zero;

                    for (var bit = 0; bit < count && start + bit < IntegerWord32.BitWidth; bit++)
                    {
                        expected |= ((word >> (start + bit)) & IntegerWord32.LowBit) << bit;
                    }

                    if (IntegerWord32.ExtractUnsigned(
                            value: word,
                            offset: (uint)offset,
                            width: (uint)width)
                        != expected)
                    {
                        throw new InvalidDataException(message: "VALU bit-field extraction boundary mismatch.");
                    }
                }
            }
        }
    }

    private static void VerifyMedian()
    {
        ReadOnlySpan<uint> values = [0U, 1U, 0x7FFFFFFFU, 0x80000000U, uint.MaxValue];

        foreach (var first in values)
        {
            foreach (var second in values)
            {
                foreach (var third in values)
                {
                    if (IntegerWord32.Median(
                            first: first,
                            second: second,
                            third: third)
                        != SortedMiddle(
                            first: first,
                            second: second,
                            third: third)
                        || IntegerWord32.Median(
                            first: unchecked((int)first),
                            second: unchecked((int)second),
                            third: unchecked((int)third))
                        != SortedMiddle(
                            first: unchecked((int)first),
                            second: unchecked((int)second),
                            third: unchecked((int)third)))
                    {
                        throw new InvalidDataException(message: "VALU median ordering mismatch.");
                    }
                }
            }
        }
    }

    private static T SortedMiddle<T>(
        T first,
        T second,
        T third) where T : unmanaged, IComparable<T>
    {
        if (first.CompareTo(other: second) > 0)
        {
            (first, second) = (second, first);
        }

        if (second.CompareTo(other: third) > 0)
        {
            (second, third) = (third, second);
        }

        return first.CompareTo(other: second) > 0
            ? first
            : second;
    }
}
