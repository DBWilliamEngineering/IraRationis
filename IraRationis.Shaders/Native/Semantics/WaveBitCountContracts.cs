// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using static IraRationis.Shaders.Native.Constants.Gfx10IntegerVectorOpcodeConstants;

namespace IraRationis.Shaders.Native.Semantics;

internal static class WaveBitCountContracts
{
    private const uint Vop3Base = 0xD4000000U;

    private const int OpcodeShift = 16;

    private const uint InlineNegativeOne = 193U;

    private const uint InlineZero = 128U;

    private const int SecondSelectorShift = 9;

    private const uint EndProgram = 0xBF810000U;

    internal static void Verify()
    {
        uint[] masks = [0U, uint.MaxValue, 0x80000000U, 1U, 0xAAAAAAAAU, 0x55555555U];
        uint[] addends = [0U, 1U, uint.MaxValue];

        WaveBitCountOperation[] operations =
        [
            WaveBitCountOperation.PopulationCountAdd,
            WaveBitCountOperation.LowerLaneCountAdd, WaveBitCountOperation.UpperLaneCountAdd
        ];

        foreach (var operation in operations)
        {
            foreach (var mask in masks)
            {
                foreach (var addend in addends)
                {
                    for (var lane = 0; lane < WaveBitCountOperations.Wave64; lane++)
                    {
                        var expected = addend;

                        for (var bit = 0; bit < WaveBitCountOperations.Wave32; bit++)
                        {
                            var selected = operation switch
                            {
                                WaveBitCountOperation.PopulationCountAdd => true,
                                WaveBitCountOperation.LowerLaneCountAdd => bit < lane,
                                WaveBitCountOperation.UpperLaneCountAdd => bit + WaveBitCountOperations.Wave32 < lane,
                                var _ => false
                            };

                            if (selected && (mask & (1U << bit)) != 0)
                            {
                                expected = unchecked(expected + 1U);
                            }
                        }

                        if (WaveBitCountOperations.Evaluate(
                                operation: operation,
                                mask: mask,
                                addend: addend,
                                lane: lane)
                            != expected)
                        {
                            throw new InvalidOperationException(message: "Wave bit-count arithmetic differs.");
                        }
                    }
                }
            }
        }

        var lower = Encode(opcode: Vop3MaskBitCountLowOpcode);
        var upper = Encode(opcode: Vop3MaskBitCountHighOpcode);
        var count = Encode(opcode: Vop3BitCountAddOpcode);

        var lowerSource = WaveRegisterCompiler.Lower(
            code: lower,
            wave64: true,
            vgprs: 1);

        var upperSource = WaveRegisterCompiler.Lower(
            code: upper,
            wave64: true,
            vgprs: 1);

        var countSource = WaveRegisterCompiler.Lower(
            code: count,
            wave64: false,
            vgprs: 1);

        if (!lowerSource.Contains(
                value: "min(lane,32u)",
                comparisonType: StringComparison.Ordinal)
            || !upperSource.Contains(
                value: "lane<32u?0u:lane-32u",
                comparisonType: StringComparison.Ordinal)
            || !countSource.Contains(
                value: "countbits(countMask)+countAddend",
                comparisonType: StringComparison.Ordinal)
            || !lowerSource.Contains(
                value: "if(active)",
                comparisonType: StringComparison.Ordinal))
        {
            throw new InvalidOperationException(message: "Wave bit-count HLSL lowering differs.");
        }

        ExpectRefused(
            code: upper,
            wave64: false);

        var modified = Encode(opcode: Vop3MaskBitCountLowOpcode);
        modified[1] |= 1; // Nonzero VOP3 modifier field in word zero.

        ExpectRefused(
            code: modified,
            wave64: true);
    }

    private static byte[] Encode(
        int opcode)
    {
        var code = new byte[3 * sizeof(uint)];

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: code,
            value: Vop3Base | ((uint)opcode << OpcodeShift));

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: code.AsSpan(start: sizeof(uint)),
            value: InlineNegativeOne | (InlineZero << SecondSelectorShift));

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: code.AsSpan(start: sizeof(ulong)),
            value: EndProgram);

        return code;
    }

    private static void ExpectRefused(
        byte[] code,
        bool wave64)
    {
        try
        {
            _ = WaveRegisterCompiler.Lower(
                code: code,
                wave64: wave64,
                vgprs: 1);
        }
        catch (NotSupportedException)
        {
            return;
        }

        throw new InvalidOperationException(message: "Unsupported wave bit-count form was admitted.");
    }
}
