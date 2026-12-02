// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using IraRationis.Shaders.Scalar;

namespace IraRationis.Shaders.Native;

/// <summary>Uniform wave-level EXEC mutations for the bounded register oracle.</summary>
internal static class LogicalExecLowering
{
    internal const string RefreshActive = "active=(execMask[lane>>5]&(1u<<(lane&31)))!=0u;";

    private static string Pair(uint index, Gfx10Instruction instruction)
    {
        if (index == 126)
        {
            return "execMask";
        }

        if (index < ScalarFlowCompiler.Registers - 1 && (index & 1U) == 0)
        {
            return $"uint2(s[{index}],s[{index + 1}])";
        }

        throw new NotSupportedException($"EXEC pair operand {index} at 0x{instruction.Offset:X}");
    }

    private static void WritePair(StringBuilder source, uint index, string value, Gfx10Instruction instruction)
    {
        if (index == 126)
        {
            source.AppendLine($"execMask={value}; {RefreshActive}");

            return;
        }

        if (index >= ScalarFlowCompiler.Registers - 1 || (index & 1U) != 0)
        {
            throw new NotSupportedException($"EXEC pair destination {index} at 0x{instruction.Offset:X}");
        }

        source.AppendLine($"s[{index}]={value}.x; s[{index + 1}]={value}.y;");
    }

    internal static bool TryEmit(StringBuilder source, Gfx10Instruction instruction, int lanes, int vgprs)
    {
        var word = instruction.Word0;
        var opcode = instruction.Opcode;
        var destination = (word >> 16) & 127U;
        var first = word & 255U;
        var second = (word >> 8) & 255U;

        if (instruction.Encoding == Gfx10Encoding.Sopp && opcode is 8 or 9)
        {
            source.AppendLine(
                $"pc=((execMask.x|execMask.y){(opcode == 8 ? "==" : "!=")}0u)?{instruction.Target}u:{instruction.Next}u;");

            return true;
        }

        if (instruction.Encoding == Gfx10Encoding.Sop1 && opcode == 3 &&
            (first is 126 or 127 || destination is 126 or 127))
        {
            // Limit wave32 to EXEC_LO. The high half is not exposed as ordinary storage.
            if (lanes == 32 && (first == 127 || destination == 127))
            {
                throw new NotSupportedException("Wave32 EXEC_HI access is not admitted.");
            }

            var value = first switch
            {
                126 => "execMask.x", 127 => "execMask.y",
                < ScalarFlowCompiler.Registers => $"s[{first}]",
                >= 128 and <= 192 => $"{first - 128}u",
                >= 193 and <= 208 => $"0x{unchecked(0U - (first - 192)):X8}u",
                255 when instruction.Bytes == 8 => $"0x{instruction.Word1:X8}u",
                _ => throw new NotSupportedException("Unsupported EXEC source")
            };

            if (destination is 126 or 127)
            {
                source.AppendLine($"execMask.{(destination == 126 ? "x" : "y")}={value}; {RefreshActive}");
            }
            else if (destination < ScalarFlowCompiler.Registers)
            {
                source.AppendLine($"s[{destination}]={value};");
            }
            else
            {
                throw new NotSupportedException("Unsupported EXEC destination");
            }
        }
        else if (instruction.Encoding == Gfx10Encoding.Sop1 && opcode == 4 && (first == 126 || destination == 126))
        {
            if (lanes != 64)
            {
                throw new NotSupportedException("Wave32 64-bit EXEC operation is not admitted.");
            }

            source.AppendLine($"uint2 result={Pair(first, instruction)};");
            WritePair(source, destination, "result", instruction);
        }
        else if (instruction.Encoding == Gfx10Encoding.Sop1 && opcode is >= 0x24 and <= 0x2b)
        {
            if (lanes != 64 || destination == 126)
            {
                throw new NotSupportedException("Unsupported saveexec pair or wave size.");
            }

            var operation = opcode switch
            {
                0x24 => "previous&operand", 0x25 => "previous|operand", 0x26 => "previous^operand",
                0x27 => "previous&~operand", 0x28 => "previous|~operand", 0x29 => "~(previous&operand)",
                0x2a => "~(previous|operand)", _ => "~(previous^operand)"
            };
            source.AppendLine($"uint2 previous=execMask; uint2 operand={Pair(first, instruction)};");
            WritePair(source, destination, "previous", instruction);
            source.AppendLine($"execMask={operation}; scc=(execMask.x|execMask.y)!=0u?1u:0u; {RefreshActive}");
        }
        else if (instruction.Encoding == Gfx10Encoding.Sop2
                 && opcode is 0xb or 0xf or 0x11 or 0x13 or 0x15 or 0x17 or 0x19 or 0x1b or 0x1d &&
                 (first == 126 || second == 126 || destination == 126))
        {
            if (lanes != 64)
            {
                throw new NotSupportedException("Wave32 64-bit EXEC operation is not admitted.");
            }

            var operation = opcode switch
            {
                0xb => "scc!=0u?a:b", 0xf => "a&b", 0x11 => "a|b", 0x13 => "a^b",
                0x15 => "a&~b", 0x17 => "a|~b", 0x19 => "~(a&b)", 0x1b => "~(a|b)", _ => "~(a^b)"
            };
            source.AppendLine(
                $"uint2 a={Pair(first, instruction)}; uint2 b={Pair(second, instruction)}; uint2 result={operation};");
            WritePair(source, destination, "result", instruction);

            if (opcode != 0xb)
            {
                source.AppendLine("scc=(result.x|result.y)!=0u?1u:0u;");
            }
        }
        else if (instruction.Encoding == Gfx10Encoding.Vopc && opcode is >= 0x91 and <= 0x96 or >= 0xd1 and <= 0xd6)
        {
            // GFX10 CMPX writes EXEC, not VCC. Only admitted integer comparisons with plain operands.
            var selector = word & 511U;
            var vector = (word >> 9) & 255U;

            if (instruction.Bytes != 4 || vector >= (uint)vgprs)
            {
                throw new NotSupportedException("CMPX extended operand or invalid VGPR.");
            }

            var left = selector switch
            {
                < ScalarFlowCompiler.Registers => $"s[{selector}]",
                >= 128 and <= 192 => $"{selector - 128}u",
                >= 193 and <= 208 => $"0x{unchecked(0U - (selector - 192)):X8}u",
                >= 256 when selector - 256 < (uint)vgprs => $"v[{selector - 256}]",
                _ => throw new NotSupportedException("CMPX unsupported source.")
            };
            var right = $"v[{vector}]";

            if (opcode < 0xa0)
            {
                left = $"asint({left})";
                right = $"asint({right})";
            }

            var comparison = (opcode & 15) switch { 1 => "<", 2 => "==", 3 => "<=", 4 => ">", 5 => "!=", _ => ">=" };
            source.AppendLine(
                $"MaskPredicates[lane]=(active && ({left}{comparison}{right}))?1u:0u; GroupMemoryBarrierWithGroupSync();");
            source.AppendLine(
                $"if(lane==0u) {{ uint2 ballot=uint2(0u,0u); [unroll] for(uint j=0;j<{lanes}u;j++) {{ ballot[j>>5] |= MaskPredicates[j]<<(j&31); }} MaskBallot=ballot; }}");
            source.AppendLine(
                $"GroupMemoryBarrierWithGroupSync(); execMask=MaskBallot; {RefreshActive} GroupMemoryBarrierWithGroupSync();");
        }
        else
        {
            return false;
        }

        source.AppendLine($"pc={instruction.Next}u;");

        return true;
    }
}
