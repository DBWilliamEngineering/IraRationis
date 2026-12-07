using System.Globalization;
using System.Text;
using Registers = IraRationis.Shaders.Native.Semantics.ScalarMaskRegisterInfo;
using Masks = IraRationis.Shaders.Native.Semantics.QuadMaskOperations;

namespace IraRationis.Shaders.Native.Semantics;

/// <summary>Emit WQM into the existing bounded scalar or logical-wave oracle.</summary>
internal static class ScalarMaskHlslEmitter
{
    private const string LowSource = "maskLo";

    private const string HighSource = "maskHi";

    private const string LowResult = "expandedLo";

    private const string HighResult = "expandedHi";

    private const string LowFolded = "foldedLo";

    private const string HighFolded = "foldedHi";

    private const string ZeroLiteral = "0u";

    private const string OneLiteral = "1u";

    private const int LowWordShift = 0;

    private const int LowWordRegisterOffset = 0;

    internal static string ExpandExpression(
        string operand)
    {
        const int thirdBitShift = Masks.QuadWidth - Masks.AdjacentBitShift;

        return
            string.Create(
                provider: CultureInfo.InvariantCulture,
                handler:
                $"(((({operand})|(({operand})>>{Masks.AdjacentBitShift}u)|(({operand})>>{Masks.AdjacentPairShift}u)|(({operand})>>{thirdBitShift}u))&0x{Masks.QuadLowBits32:X8}u)*{Masks.QuadBits}u)");
    }

    internal static bool TryEmit(
        in ScalarMaskInstruction instruction,
        StringBuilder source,
        bool logicalWave,
        int lanes)
    {
        var pair = instruction.IsPair;

        if ((logicalWave && lanes is not (Masks.Wave32LaneCount or Masks.Wave64LaneCount))
            || (pair && logicalWave && lanes != Masks.Wave64LaneCount)
            || (!logicalWave
                && (Registers.IsSpecial(operand: instruction.Source)
                    || Registers.IsSpecial(operand: instruction.Destination)))
            || (logicalWave
                && lanes == Masks.Wave32LaneCount
                && (Registers.IsHighSpecial(operand: instruction.Source)
                    || Registers.IsHighSpecial(operand: instruction.Destination))))
        {
            return false;
        }

        // Scope temporary names per instruction. Snapshot both halves before any write.
        source.AppendLine(value: "{");
        source.AppendLine(handler: $"uint {LowSource}={ReadWord(operand: instruction.Source, high: false)};");

        if (pair)
        {
            source.AppendLine(handler: $"uint {HighSource}={ReadWord(operand: instruction.Source, high: true)};");
        }

        EmitExpansion(
            source: source,
            input: LowSource,
            folded: LowFolded,
            result: LowResult);

        if (pair)
        {
            EmitExpansion(
                source: source,
                input: HighSource,
                folded: HighFolded,
                result: HighResult);
        }

        source.AppendLine(handler: $"{RegisterName(selector: instruction.Destination.Selector)}={LowResult};");

        if (pair)
        {
            source.AppendLine(
                handler:
                $"{RegisterName(selector: instruction.Destination.Selector + Registers.HighWordRegisterOffset)}={HighResult};");

            source.AppendLine(value: $"scc=({LowResult}|{HighResult})!={ZeroLiteral}?{OneLiteral}:{ZeroLiteral};");
        }
        else
        {
            source.AppendLine(value: $"scc={LowResult}!={ZeroLiteral}?{OneLiteral}:{ZeroLiteral};");
        }

        if (logicalWave && Registers.IsExec(operand: instruction.Destination))
        {
            source.AppendLine(value: LogicalExecLowering.RefreshActive);
        }

        source.AppendLine(
            provider: CultureInfo.InvariantCulture,
            handler: $"pc={instruction.Next}u;");

        source.AppendLine(value: "}");

        return true;
    }

    private static void EmitExpansion(
        StringBuilder source,
        string input,
        string folded,
        string result)
    {
        source.AppendLine(
            provider: CultureInfo.InvariantCulture,
            handler: $"uint {folded}={input}|({input}>>{Masks.AdjacentBitShift}u);");

        source.AppendLine(
            provider: CultureInfo.InvariantCulture,
            handler:
            $"uint {result}=(({folded}|({folded}>>{Masks.AdjacentPairShift}u))&0x{Masks.QuadLowBits32:X8}u)*{Masks.QuadBits}u;");
    }

    private static string ReadWord(
        ScalarMaskOperand operand,
        bool high)
    {
        if (Registers.IsRegisterOperand(operand: operand))
        {
            var registerOffset = high
                ? Registers.HighWordRegisterOffset
                : LowWordRegisterOffset;

            return RegisterName(selector: operand.Selector + registerOffset);
        }

        var shift = high
            ? IntegerWord32.BitWidth
            : LowWordShift;

        var bits = unchecked((uint)(operand.Bits >> shift));

        return string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $"0x{bits:X8}u");
    }

    private static string RegisterName(
        int selector)
    {
        return selector switch
        {
            Registers.VccLowSelector => "vccMask.x",
            Registers.VccHighSelector => "vccMask.y",
            Registers.ExecLowSelector => "execMask.x",
            Registers.ExecHighSelector => "execMask.y",

            var _ => string.Create(
                provider: CultureInfo.InvariantCulture,
                handler: $"scalarRegisters[{selector}]")
        };
    }
}
