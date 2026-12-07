// SPDX-License-Identifier: GPL-3.0-or-later

using System.Numerics;
using System.Text;
using static IraRationis.Shaders.Native.Constants.Gfx10IntegerVectorEncodingConstants;
using static IraRationis.Shaders.Native.Constants.Gfx10IntegerVectorOpcodeConstants;

namespace IraRationis.Shaders.Native.Semantics;

internal enum WaveBitCountOperation : byte
{
    PopulationCountAdd,

    LowerLaneCountAdd,

    UpperLaneCountAdd
}

/// <summary>Modifier-free VOP3A bit counts; MBCNT uses the logical lane, not host lane order.</summary>
internal readonly record struct WaveBitCountInstruction(
    WaveBitCountOperation Operation,
    int Destination,
    uint MaskSelector,
    uint AddendSelector)
{
    internal static bool IsOpcode(
        Gfx10Instruction instruction)
    {
        return instruction.Encoding == Gfx10Encoding.Vop3
            && instruction.Opcode is Vop3BitCountAddOpcode or Vop3MaskBitCountLowOpcode or Vop3MaskBitCountHighOpcode;
    }

    internal static bool TryDecode(
        Gfx10Instruction instruction,
        int vgprs,
        int lanes,
        out WaveBitCountInstruction decoded)
    {
        decoded = default(WaveBitCountInstruction);

        if (!IsOpcode(instruction: instruction)
            || instruction.Flow != Gfx10Flow.Next
            || instruction.Bytes != ExtendedInstructionBytes
            || vgprs is < MinimumVectorRegisters or > MaximumVectorRegisters
            || lanes is not (WaveBitCountOperations.Wave32 or WaveBitCountOperations.Wave64)
            || (instruction.Word0 & Vop3Word0ModifierMask) != NoModifiers
            || instruction.Word1 >> ThirdOperandShift != NoModifiers)
        {
            return false;
        }

        var operation = instruction.Opcode switch
        {
            Vop3BitCountAddOpcode => WaveBitCountOperation.PopulationCountAdd,
            Vop3MaskBitCountLowOpcode => WaveBitCountOperation.LowerLaneCountAdd,
            Vop3MaskBitCountHighOpcode => WaveBitCountOperation.UpperLaneCountAdd,
            var _ => throw new InvalidOperationException(message: "Invalid wave bit-count opcode.")
        };

        var destination = (int)(instruction.Word0 & VectorRegisterIndexMask);

        if (destination >= vgprs
            || (operation == WaveBitCountOperation.UpperLaneCountAdd && lanes != WaveBitCountOperations.Wave64))
        {
            return false;
        }

        decoded = new WaveBitCountInstruction(
            Operation: operation,
            Destination: destination,
            MaskSelector: instruction.Word1 & OperandSelectorMask,
            AddendSelector: (instruction.Word1 >> SecondOperandShift) & OperandSelectorMask);

        // Selector authority is checked by the consuming logical-wave backend.
        return true;
    }
}

internal static class WaveBitCountOperations
{
    internal const int Wave32 = IntegerWord32.BitWidth;

    internal const int Wave64 = Wave32 * 2;

    private const int EmptyCount = 0;

    private const uint AllBits = uint.MaxValue;

    internal static uint Evaluate(
        WaveBitCountOperation operation,
        uint mask,
        uint addend,
        int lane)
    {
        var count = operation switch
        {
            WaveBitCountOperation.PopulationCountAdd => Wave32,
            WaveBitCountOperation.LowerLaneCountAdd => Math.Clamp(
                value: lane,
                min: EmptyCount,
                max: Wave32),
            WaveBitCountOperation.UpperLaneCountAdd => Math.Clamp(
                value: lane - Wave32,
                min: EmptyCount,
                max: Wave32),
            var _ => throw new ArgumentOutOfRangeException(paramName: nameof(operation))
        };

        var lowerMask = count == EmptyCount
            ? IntegerWord32.Zero
            : AllBits >> (Wave32 - count);

        return unchecked((uint)BitOperations.PopCount(value: mask & lowerMask) + addend);
    }

    internal static void Emit(
        StringBuilder source,
        WaveBitCountInstruction instruction,
        string mask,
        string addend,
        int next)
    {
        source.AppendLine(handler: $"if(active) {{ uint countMask={mask}; uint countAddend={addend};");

        if (instruction.Operation != WaveBitCountOperation.PopulationCountAdd)
        {
            var count = instruction.Operation switch
            {
                WaveBitCountOperation.LowerLaneCountAdd => $"min(lane,{Wave32}u)",
                WaveBitCountOperation.UpperLaneCountAdd => $"(lane<{Wave32}u?0u:lane-{Wave32}u)",
                var _ => throw new ArgumentOutOfRangeException(paramName: nameof(instruction))
            };

            // Avoid a shift by 32, including on targets which speculate both
            // sides of the conditional expression. Lane count is logical.
            source.AppendLine(handler: $"uint lowerCount={count};");

            source.AppendLine(
                handler:
                $"uint lowerMask=lowerCount==0u?0u:0x{AllBits:X8}u>>(({Wave32}u-lowerCount)&{IntegerWord32.ShiftCountMask}u);");

            source.AppendLine(value: "countMask&=lowerMask;");
        }

        source.AppendLine(
            handler: $"vectorRegisters[{instruction.Destination}]=countbits(countMask)+countAddend; }} pc={next}u;");
    }
}
