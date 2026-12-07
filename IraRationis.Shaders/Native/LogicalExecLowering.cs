// /*
//  * @file LogicalExecLowering.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Native\LogicalExecLowering.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file LogicalExecLowering.cs
 * @description Lowers logical wave predicates, VCC and conditional selection for the bounded GPU oracle.
 * @author Damon William
 * @date 2026-12-02
 * @details Extended 2026-12-04 to cover VCC, comparisons and conditional selection.
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Text;
using IraRationis.Shaders.Native.Semantics;
using IraRationis.Shaders.Scalar;

namespace IraRationis.Shaders.Native;

internal static class LogicalExecLowering
{
    internal const string RefreshActive = "active=((lane<32u?execMask.x:execMask.y)&(1u<<(lane&31)))!=0u;";

    private const uint VccLow = 106;

    private const uint VccHigh = 107;

    private const uint ExecLow = 126;

    private const uint ExecHigh = 127;

    private const uint Literal = 255;

    internal static bool TryEmit(
        StringBuilder source,
        Gfx10Instruction instruction,
        int lanes,
        int vgprs)
    {
        if (WaveBitCountInstruction.IsOpcode(instruction: instruction))
        {
            if (!WaveBitCountInstruction.TryDecode(
                    instruction: instruction,
                    vgprs: vgprs,
                    lanes: lanes,
                    decoded: out var count))
            {
                throw Unsupported(instruction: instruction);
            }

            // Resolve both operands before emitting anything. The existing logical
            // selector resolver handles ordinary VGPR/SGPR, inline values and EXEC/VCC.
            var mask = VectorOperand(
                selector: count.MaskSelector,
                instruction: instruction,
                lanes: lanes,
                vgprs: vgprs);

            var addend = VectorOperand(
                selector: count.AddendSelector,
                instruction: instruction,
                lanes: lanes,
                vgprs: vgprs);

            WaveBitCountOperations.Emit(
                source: source,
                instruction: count,
                mask: mask,
                addend: addend,
                next: instruction.Next);

            return true;
        }

        if (ScalarMaskInstruction.IsOpcode(instruction: instruction))
        {
            if (!ScalarMaskInstruction.TryDecode(
                    native: instruction,
                    result: out var mask)
                || !mask.TryEmit(
                    source: source,
                    logicalWave: true,
                    lanes: lanes))
            {
                throw Unsupported(instruction: instruction);
            }

            return true;
        }

        var word = instruction.Word0;
        var op = instruction.Opcode;
        var d = (word >> 16) & 127U;
        var a = word & 255U;
        var b = (word >> 8) & 255U;

        if (instruction.Encoding == Gfx10Encoding.Sopp && op is >= 6 and <= 9)
        {
            var mask = op <= 7
                ? "vccMask"
                : "execMask";

            source.AppendLine(
                handler:
                $"pc=(({mask}.x|{mask}.y){((op & 1) == 0 ? "==" : "!=")}0u)?{instruction.Target}u:{instruction.Next}u;");

            return true;
        }

        if (instruction.Encoding == Gfx10Encoding.Sop1
            && op == 3
            && (IsMaskWord(selector: a) || IsMaskWord(selector: d)))
        {
            WriteWord(
                source: source,
                selector: d,
                value: ReadWord(
                    selector: a,
                    instruction: instruction,
                    lanes: lanes),
                instruction: instruction,
                lanes: lanes);
        }
        else if (instruction.Encoding == Gfx10Encoding.Sop1
                 && op == 4
                 && (IsMaskWord(selector: a) || IsMaskWord(selector: d)))
        {
            RequireWave64(
                instruction: instruction,
                lanes: lanes);

            source.AppendLine(handler: $"uint2 result={ReadPair(selector: a, instruction: instruction)};");

            WritePair(
                source: source,
                selector: d,
                value: "result",
                instruction: instruction);
        }
        else if (instruction.Encoding == Gfx10Encoding.Sop1 && op is >= 0x24 and <= 0x2b)
        {
            RequireWave64(
                instruction: instruction,
                lanes: lanes);

            if (d == ExecLow || d == ExecHigh)
            {
                throw Unsupported(instruction: instruction);
            }

            var expression = op switch
            {
                0x24 => "previous&operand", 0x25 => "previous|operand", 0x26 => "previous^operand",
                0x27 => "previous&~operand", 0x28 => "previous|~operand", 0x29 => "~(previous&operand)",
                0x2a => "~(previous|operand)", var _ => "~(previous^operand)"
            };

            source.AppendLine(
                handler: $"uint2 previous=execMask; uint2 operand={ReadPair(selector: a, instruction: instruction)};");

            WritePair(
                source: source,
                selector: d,
                value: "previous",
                instruction: instruction);

            source.AppendLine(
                handler: $"execMask={expression}; scc=(execMask.x|execMask.y)!=0u?1u:0u; {RefreshActive}");
        }
        else if (instruction.Encoding == Gfx10Encoding.Sop2
                 && IsWordLogic(op: op)
                 && (IsMaskWord(selector: a) || IsMaskWord(selector: b) || IsMaskWord(selector: d)))
        {
            source.AppendLine(
                handler:
                $"uint leftOperand={ReadWord(selector: a, instruction: instruction, lanes: lanes)}; uint rightOperand={ReadWord(selector: b, instruction: instruction, lanes: lanes)}; uint result={Logic(op: op)};");

            WriteWord(
                source: source,
                selector: d,
                value: "result",
                instruction: instruction,
                lanes: lanes);

            if (op != 0xa)
            {
                source.AppendLine(value: "scc=result!=0u?1u:0u;");
            }
        }
        else if (instruction.Encoding == Gfx10Encoding.Sop2
                 && IsPairLogic(op: op)
                 && (IsMaskWord(selector: a) || IsMaskWord(selector: b) || IsMaskWord(selector: d)))
        {
            RequireWave64(
                instruction: instruction,
                lanes: lanes);

            source.AppendLine(
                handler:
                $"uint2 leftOperand={ReadPair(selector: a, instruction: instruction)}; uint2 rightOperand={ReadPair(selector: b, instruction: instruction)}; uint2 result={Logic(op: op - 1)};");

            WritePair(
                source: source,
                selector: d,
                value: "result",
                instruction: instruction);

            if (op != 0xb)
            {
                source.AppendLine(value: "scc=(result.x|result.y)!=0u?1u:0u;");
            }
        }
        else if ((instruction.Encoding == Gfx10Encoding.Vopc || instruction.Encoding == Gfx10Encoding.Vop3)
                 && (IsCompare(op: op) || (instruction.Encoding == Gfx10Encoding.Vopc && IsCompareX(op: op))))
        {
            EmitCompare(
                source: source,
                instruction: instruction,
                lanes: lanes,
                vgprs: vgprs);
        }
        else if ((instruction.Encoding == Gfx10Encoding.Vop2 && op == 1)
                 || (instruction.Encoding == Gfx10Encoding.Vop3 && op == 0x101))
        {
            EmitSelect(
                source: source,
                instruction: instruction,
                lanes: lanes,
                vgprs: vgprs);
        }
        else
        {
            return false;
        }

        source.AppendLine(handler: $"pc={instruction.Next}u;");

        return true;
    }

    private static bool IsVcc(
        uint selector)
    {
        return selector is VccLow or VccHigh;
    }

    private static bool IsMaskWord(
        uint selector)
    {
        return IsVcc(selector: selector) || selector is ExecLow or ExecHigh;
    }

    private static bool IsInlineInteger(
        uint selector)
    {
        return selector is >= 128 and <= 208;
    }

    private static bool IsWordLogic(
        int op)
    {
        return op is 0xa or 0xe or 0x10 or 0x12 or 0x14 or 0x16 or 0x18 or 0x1a or 0x1c;
    }

    private static bool IsPairLogic(
        int op)
    {
        return IsWordLogic(op: op - 1);
    }

    private static string Logic(
        int op)
    {
        return op switch
        {
            0xa => "scc!=0u?leftOperand:rightOperand",
            0xe => "leftOperand&rightOperand",
            0x10 => "leftOperand|rightOperand",
            0x12 => "leftOperand^rightOperand",
            0x14 => "leftOperand&~rightOperand",
            0x16 => "leftOperand|~rightOperand",
            0x18 => "~(leftOperand&rightOperand)",
            0x1a => "~(leftOperand|rightOperand)",
            0x1c => "~(leftOperand^rightOperand)",
            var _ => throw new InvalidOperationException(message: "Unknown logical operation.")
        };
    }

    private static string ReadWord(
        uint selector,
        Gfx10Instruction instruction,
        int lanes)
    {
        return selector switch
        {
            < ScalarFlowCompiler.Registers => $"scalarRegisters[{selector}]",
            VccLow => "vccMask.x", VccHigh when lanes == 64 => "vccMask.y",
            ExecLow => "execMask.x", ExecHigh when lanes == 64 => "execMask.y",
            >= 128 and <= 192 => $"{selector - 128}u",
            >= 193 and <= 208 => $"0x{unchecked(0U - (selector - 192)):X8}u",
            Literal when instruction.Bytes == 8 && instruction.Encoding != Gfx10Encoding.Vop3 =>
                $"0x{instruction.Word1:X8}u",
            var _ => throw Unsupported(instruction: instruction)
        };
    }

    private static void WriteWord(
        StringBuilder source,
        uint selector,
        string value,
        Gfx10Instruction instruction,
        int lanes)
    {
        var destination = selector switch
        {
            < ScalarFlowCompiler.Registers => $"scalarRegisters[{selector}]",
            VccLow => "vccMask.x", VccHigh when lanes == 64 => "vccMask.y",
            ExecLow => "execMask.x", ExecHigh when lanes == 64 => "execMask.y",
            var _ => throw Unsupported(instruction: instruction)
        };

        source.AppendLine(handler: $"{destination}={value};");

        if (selector is ExecLow or ExecHigh)
        {
            source.AppendLine(value: RefreshActive);
        }
    }

    private static string ReadPair(
        uint selector,
        Gfx10Instruction instruction)
    {
        if (selector == VccLow)
        {
            return "vccMask";
        }

        if (selector == ExecLow)
        {
            return "execMask";
        }

        if (selector < ScalarFlowCompiler.Registers - 1 && (selector & 1U) == 0)
        {
            return $"uint2(scalarRegisters[{selector}],scalarRegisters[{selector + 1}])";
        }

        if (IsInlineInteger(selector: selector))
        {
            var value = selector <= 192
                ? selector - 128
                : unchecked(0U - (selector - 192));

            var high = selector <= 192
                ? 0U
                : uint.MaxValue;

            return $"uint2(0x{value:X8}u,0x{high:X8}u)";
        }

        throw Unsupported(instruction: instruction);
    }

    private static void WritePair(
        StringBuilder source,
        uint selector,
        string value,
        Gfx10Instruction instruction)
    {
        if (selector == VccLow)
        {
            source.AppendLine(handler: $"vccMask={value};");

            return;
        }

        if (selector == ExecLow)
        {
            source.AppendLine(handler: $"execMask={value}; {RefreshActive}");

            return;
        }

        if (selector >= ScalarFlowCompiler.Registers - 1 || (selector & 1U) != 0)
        {
            throw Unsupported(instruction: instruction);
        }

        source.AppendLine(
            handler: $"scalarRegisters[{selector}]={value}.x; scalarRegisters[{selector + 1}]={value}.y;");
    }

    private static bool IsCompare(
        int op)
    {
        return op is >= 0 and <= 0xf or >= 0x81 and <= 0x86 or >= 0xc1 and <= 0xc6;
    }

    private static bool IsCompareX(
        int op)
    {
        return op is >= 0x10 and <= 0x1f or >= 0x91 and <= 0x96 or >= 0xd1 and <= 0xd6;
    }

    private static void RequirePlainVop3(
        Gfx10Instruction instruction)
    {
        if (instruction.Bytes != 8 || (instruction.Word0 & 0x0000FF00U) != 0 || (instruction.Word1 & 0xF8000000U) != 0)
        {
            throw Unsupported(instruction: instruction);
        }
    }

    private static void RequirePlainVop2(
        Gfx10Instruction instruction,
        uint selector)
    {
        if (instruction.Bytes
            != (selector == Literal
                ? 8
                : 4)
            || selector is 0xe9 or 0xea or 0xf9 or 0xfa)
        {
            throw Unsupported(instruction: instruction);
        }
    }

    private static string VectorOperand(
        uint selector,
        Gfx10Instruction instruction,
        int lanes,
        int vgprs)
    {
        return selector switch
        {
            >= 256 when selector - 256 < (uint)vgprs => $"vectorRegisters[{selector - 256}]",
            240 => "0x3F000000u", 241 => "0xBF000000u", 242 => "0x3F800000u", 243 => "0xBF800000u",
            244 => "0x40000000u", 245 => "0xC0000000u", 246 => "0x40800000u", 247 => "0xC0800000u",
            var _ => ReadWord(
                selector: selector,
                instruction: instruction,
                lanes: lanes)
        };
    }

    private static void EmitCompare(
        StringBuilder source,
        Gfx10Instruction instruction,
        int lanes,
        int vgprs)
    {
        var wide = instruction.Encoding == Gfx10Encoding.Vop3;

        var left = wide
            ? instruction.Word1 & 511U
            : instruction.Word0 & 511U;

        var right = wide
            ? (instruction.Word1 >> 9) & 511U
            : 256U + ((instruction.Word0 >> 9) & 255U);

        var compareX = !wide && IsCompareX(op: instruction.Opcode);

        var destination = wide
            ? instruction.Word0 & 255U
            : VccLow;

        if (wide)
        {
            RequirePlainVop3(instruction: instruction);

            if (((instruction.Word1 >> 18) & 511U) != 0)
            {
                throw Unsupported(instruction: instruction);
            }
        }
        else
        {
            RequirePlainVop2(
                instruction: instruction,
                selector: left);
        }

        // Ordinary compare writes VCC or an explicit SGPR mask; compareX updates EXEC alone.
        // Reject special destinations rather than guessing their semantics.
        if (destination != VccLow
            && (destination >= ScalarFlowCompiler.Registers
                || (lanes == 64 && ((destination & 1U) != 0 || destination >= ScalarFlowCompiler.Registers - 1))))
        {
            throw Unsupported(instruction: instruction);
        }

        var leftValue = VectorOperand(
            selector: left,
            instruction: instruction,
            lanes: lanes,
            vgprs: vgprs);

        var rightValue = VectorOperand(
            selector: right,
            instruction: instruction,
            lanes: lanes,
            vgprs: vgprs);

        var opcode = compareX
            ? instruction.Opcode - 0x10
            : instruction.Opcode;

        string predicate;

        if (opcode <= 0xf)
        {
            source.AppendLine(handler: $"float left=asfloat({leftValue}); float right=asfloat({rightValue});");

            if (opcode is >= 7 and <= 14)
            {
                source.AppendLine(value: "bool unordered=isnan(left) || isnan(right);");
            }

            predicate = FloatComparison(comparison: opcode);
        }
        else
        {
            var comparison = (opcode & 15) switch
            {
                1 => "<", 2 => "==", 3 => "<=", 4 => ">", 5 => "!=", var _ => ">="
            };

            predicate = opcode < 0xc0
                ? $"asint({leftValue}){comparison}asint({rightValue})"
                : $"{leftValue}{comparison}{rightValue}";
        }

        source.AppendLine(
            handler: $"MaskPredicates[lane]=(active && ({predicate}))?1u:0u; GroupMemoryBarrierWithGroupSync();");

        // FXC can fail on a dynamically indexed vector-component compound assignment.
        // Reduce each half into a scalar, then publish the complete mask once.
        source.AppendLine(value: "if(lane==0u) { uint ballotLow=0u; uint ballotHigh=0u;");

        source.AppendLine(
            value:
            "[unroll] for(uint ballotLowLane=0u;ballotLowLane<32u;ballotLowLane++) { ballotLow=ballotLow|(MaskPredicates[ballotLowLane]<<ballotLowLane); }");

        if (lanes == 64)
        {
            source.AppendLine(
                value:
                "[unroll] for(uint ballotHighLane=0u;ballotHighLane<32u;ballotHighLane++) { ballotHigh=ballotHigh|(MaskPredicates[32u+ballotHighLane]<<ballotHighLane); }");
        }

        source.AppendLine(value: "uint2 ballot=uint2(ballotLow,ballotHigh); MaskBallot=ballot; }");
        source.AppendLine(value: "GroupMemoryBarrierWithGroupSync();");

        if (compareX)
        {
            source.AppendLine(value: $"execMask=MaskBallot; {RefreshActive}");
        }
        else if (lanes == 64)
        {
            WritePair(
                source: source,
                selector: destination,
                value: "MaskBallot",
                instruction: instruction);
        }
        else
        {
            WriteWord(
                source: source,
                selector: destination,
                value: "MaskBallot.x",
                instruction: instruction,
                lanes: lanes);
        }

        // All lanes must finish reading the ballot before another compare can overwrite it.
        source.AppendLine(value: "GroupMemoryBarrierWithGroupSync();");
    }

    private static void EmitSelect(
        StringBuilder source,
        Gfx10Instruction instruction,
        int lanes,
        int vgprs)
    {
        var wide = instruction.Encoding == Gfx10Encoding.Vop3;

        var destination = wide
            ? instruction.Word0 & 255U
            : (instruction.Word0 >> 17) & 255U;

        var left = wide
            ? instruction.Word1 & 511U
            : instruction.Word0 & 511U;

        var right = wide
            ? (instruction.Word1 >> 9) & 511U
            : 256U + ((instruction.Word0 >> 9) & 255U);

        var mask = wide
            ? (instruction.Word1 >> 18) & 511U
            : VccLow;

        if (wide)
        {
            RequirePlainVop3(instruction: instruction);
        }
        else
        {
            RequirePlainVop2(
                instruction: instruction,
                selector: left);
        }

        if (destination >= (uint)vgprs
            || (mask != VccLow
                && mask != ExecLow
                && (mask >= ScalarFlowCompiler.Registers
                    || (lanes == 64 && ((mask & 1U) != 0 || mask >= ScalarFlowCompiler.Registers - 1)))))
        {
            throw Unsupported(instruction: instruction);
        }

        var value = lanes == 64
            ? ReadPair(
                selector: mask,
                instruction: instruction)
            : $"uint2({ReadWord(selector: mask, instruction: instruction, lanes: lanes)},0u)";

        source.AppendLine(
            handler:
            $"uint2 selectMask={value}; if(active) {{ uint selectLeft={VectorOperand(selector: left, instruction: instruction, lanes: lanes, vgprs: vgprs)}; uint selectRight={VectorOperand(selector: right, instruction: instruction, lanes: lanes, vgprs: vgprs)}; vectorRegisters[{destination}]=((lane<32u?selectMask.x:selectMask.y)&(1u<<(lane&31)))!=0u?selectRight:selectLeft; }}");
    }

    private static string FloatComparison(
        int comparison)
    {
        return comparison switch
        {
            0 => "false",
            1 => "left<right",
            2 => "left==right",
            3 => "left<=right",
            4 => "left>right",
            5 => "left<right || left>right",
            6 => "left>=right",
            7 => "!unordered",
            8 => "unordered",
            9 => "unordered || left<right",
            10 => "unordered || left==right",
            11 => "unordered || left<=right",
            12 => "unordered || left>right",
            13 => "unordered || left<right || left>right",
            14 => "unordered || left>=right",
            var _ => "true"
        };
    }

    private static void RequireWave64(
        Gfx10Instruction instruction,
        int lanes)
    {
        if (lanes != 64)
        {
            throw Unsupported(instruction: instruction);
        }
    }

    private static NotSupportedException Unsupported(
        Gfx10Instruction instruction)
    {
        return new NotSupportedException(
            message: $"Logical mask: {instruction.Encoding}:0x{instruction.Opcode:X} at 0x{instruction.Offset:X}");
    }
}
