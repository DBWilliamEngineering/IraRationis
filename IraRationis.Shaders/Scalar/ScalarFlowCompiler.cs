// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using IraRationis.Shaders.Native;

namespace IraRationis.Shaders.Scalar;

/// <summary>
///     Bounded SALU lowering with SCC, branches and literal operands. This is an executable register-state
///     adapter for differential testing, not a guest stage replacement. Rejects memory, EXEC and vector effects.
/// </summary>
public static class ScalarFlowCompiler
{
    public const int TranslatorVersion = 2;
    public const int Registers = 102;
    public const int StatusWord = 103;
    public const int StateWords = 104;
    private const int MaxInstructions = 1024;
    private const int MaxSteps = 4096;

    public static string Lower(ReadOnlySpan<byte> code)
    {
        var instructions = Gfx10ControlFlow.Decode(code);

        if (instructions.Length > MaxInstructions)
        {
            throw new NotSupportedException("SALU flow: instruction limit");
        }

        if (!instructions.Any(static i => i.Encoding == Gfx10Encoding.Sopp && i.Opcode == 1))
        {
            throw new NotSupportedException("SALU flow: no reachable endpgm");
        }

        var source = new StringBuilder("Buffer<uint> Input : register(t0);\nRWBuffer<uint> Output : register(u0);\n" +
                                       "[numthreads(1,1,1)] void main() {\nuint s[102];\n" +
                                       "[unroll] for(uint j=0;j<102;j++) s[j]=Input[j];\nuint scc=Input[102]!=0?1u:0u; uint pc=0; bool done=false;\n"
                                       +
                                       $"[loop] for(uint step=0;step<{MaxSteps};step++) {{\nswitch(pc) {{\n");

        foreach (var i in instructions)
        {
            source.AppendLine($"case {i.Offset}u: {{");
            Emit(source, i);
            source.AppendLine("break; }");
        }

        source.AppendLine("default: { step=4096; break; }\n}\nif(done) break;\n}\n" +
                          "[unroll] for(uint j=0;j<102;j++) Output[j]=done?s[j]:0u;\n" +
                          "Output[102]=done?scc:0u; Output[103]=done?1u:0u;\n}");

        return source.ToString();
    }

    internal static void Emit(StringBuilder s, Gfx10Instruction i)
    {
        var w = i.Word0;

        if (i.Encoding == Gfx10Encoding.Sopp)
        {
            switch (i.Opcode)
            {
                case 0:
                case 0xc:
                case 0x20:
                case 0x21:
                case 0x22:
                case 0x23:
                    Next(s, i);

                    return;

                case 1:
                    s.AppendLine("done=true;");

                    return;

                case 2:
                    s.AppendLine($"pc={i.Target}u;");

                    return;

                case 4:
                case 5:
                    s.AppendLine($"pc=(scc{(i.Opcode == 4 ? "==" : "!=")}0u)?{i.Target}u:{i.Next}u;");

                    return;

                default:
                    throw Unsupported(i);
            }
        }

        if (i.Encoding == Gfx10Encoding.Sopc && i.Opcode <= 11)
        {
            var a = Operand(w & 255, i);
            var b = Operand((w >> 8) & 255, i);
            var compare = (i.Opcode % 6) switch { 0 => "==", 1 => "!=", 2 => ">", 3 => ">=", 4 => "<", _ => "<=" };

            if (i.Opcode < 6)
            {
                a = $"asint({a})";
                b = $"asint({b})";
            }

            s.AppendLine($"scc=({a}{compare}{b})?1u:0u;");
            Next(s, i);

            return;
        }

        var d = (int)((w >> 16) & 127);

        if (d >= Registers)
        {
            throw Unsupported(i);
        }

        if (i.Encoding == Gfx10Encoding.Sopk && i.Opcode == 0)
        {
            s.AppendLine($"s[{d}]=0x{unchecked((uint)(short)w):X8}u;");
        }
        else if (i.Encoding == Gfx10Encoding.Sop1 && i.Opcode is 4 or 6 or 8)
        {
            var source = w & 255U;

            if (d >= Registers - 1 || (d & 1) != 0 || source >= Registers - 1 || (source & 1U) != 0)
            {
                throw Unsupported(i);
            }

            // Snapshot the entire source before writing either destination dword.
            s.AppendLine($"uint lo=s[{source}]; uint hi=s[{source + 1}];");

            if (i.Opcode == 6)
            {
                s.AppendLine($"if(scc!=0u) {{ s[{d}]=lo; s[{d + 1}]=hi; }}");
            }
            else if (i.Opcode == 8)
            {
                s.AppendLine($"s[{d}]=~lo; s[{d + 1}]=~hi; scc=(~lo|~hi)!=0u?1u:0u;");
            }
            else
            {
                s.AppendLine($"s[{d}]=lo; s[{d + 1}]=hi;");
            }
        }
        else if (i.Encoding == Gfx10Encoding.Sop1 && i.Opcode is 3 or 5 or 7)
        {
            var a = Operand(w & 255, i);

            if (i.Opcode == 5)
            {
                s.AppendLine($"if(scc!=0) s[{d}]={a};");
            }
            else if (i.Opcode == 7)
            {
                s.AppendLine($"s[{d}]=~{a}; scc=s[{d}]!=0?1u:0u;");
            }
            else
            {
                s.AppendLine($"s[{d}]={a};");
            }
        }
        else if (i.Encoding == Gfx10Encoding.Sop2
                 && i.Opcode is 0xb or 0xf or 0x11 or 0x13 or 0x15 or 0x17 or 0x19 or 0x1b or 0x1d)
        {
            var a = w & 255U;
            var b = (w >> 8) & 255U;

            if (d >= Registers - 1 || (d & 1) != 0 || a >= Registers - 1 || (a & 1U) != 0 ||
                b >= Registers - 1 || (b & 1U) != 0)
            {
                throw Unsupported(i);
            }

            var expression = i.Opcode switch
            {
                0xb => "scc!=0u?a:b", 0xf => "a&b", 0x11 => "a|b", 0x13 => "a^b", 0x15 => "a&~b",
                0x17 => "a|~b", 0x19 => "~(a&b)", 0x1b => "~(a|b)", 0x1d => "~(a^b)",
                _ => throw Unsupported(i)
            };
            s.AppendLine($"uint2 a=uint2(s[{a}],s[{a + 1}]); uint2 b=uint2(s[{b}],s[{b + 1}]);");
            s.AppendLine($"uint2 r={expression}; s[{d}]=r.x; s[{d + 1}]=r.y;");

            if (i.Opcode != 0xb)
            {
                s.AppendLine("scc=(r.x|r.y)!=0u?1u:0u;");
            }
        }
        else if (i.Encoding == Gfx10Encoding.Sop2)
        {
            var a = Operand(w & 255, i);
            var b = Operand((w >> 8) & 255, i);
            s.AppendLine($"uint a={a}; uint b={b};");
            var expr = i.Opcode switch
            {
                0 or 2 => "a+b", 1 or 3 => "a-b", 4 => "a+b+scc", 5 => "a-b-scc",
                6 => "asint(a)<asint(b)?a:b", 7 => "a<b?a:b", 8 => "asint(a)>asint(b)?a:b", 9 => "a>b?a:b",
                0xa => "scc!=0?a:b", 0xe => "a&b", 0x10 => "a|b", 0x26 => "a*b",
                0x12 => "a^b", 0x14 => "a&~b", 0x16 => "a|~b", 0x18 => "~(a&b)",
                0x1a => "~(a|b)", 0x1c => "~(a^b)", 0x1e => "a<<(b&31u)",
                0x20 => "a>>(b&31u)", 0x22 => "asuint(asint(a)>>(b&31u))",
                _ => throw Unsupported(i)
            };
            s.AppendLine($"uint r={expr}; s[{d}]=r;");

            if (i.Opcode is not (0xa or 0x26))
            {
                var condition = i.Opcode switch
                {
                    0 => "r<a", 1 => "a<b", 2 => "((~(a^b)&(a^r))&0x80000000u)!=0u",
                    3 => "(((a^b)&(a^r))&0x80000000u)!=0u",
                    4 => "(a+b)<a || r<(a+b)", 5 => "a<b || (a-b)<scc",
                    6 => "asint(a)<asint(b)", 7 => "a<b", 8 => "asint(a)>asint(b)", 9 => "a>b", _ => "r!=0"
                };
                s.AppendLine($"scc=({condition})?1u:0u;");
            }
        }
        else
        {
            throw Unsupported(i);
        }

        Next(s, i);
    }

    private static string Operand(uint value, Gfx10Instruction instruction)
    {
        return value switch
        {
            < Registers => $"s[{value}]",
            >= 128 and <= 192 => $"{value - 128}u",
            >= 193 and <= 208 => $"0x{unchecked(0U - (value - 192)):X8}u",
            255 when instruction.Bytes == 8 => $"0x{instruction.Word1:X8}u",
            _ => throw Unsupported(instruction)
        };
    }

    private static void Next(StringBuilder s, Gfx10Instruction instruction)
    {
        s.AppendLine($"pc={instruction.Next}u;");
    }

    private static NotSupportedException Unsupported(Gfx10Instruction instruction)
    {
        return new NotSupportedException(
            $"SALU flow: {instruction.Encoding}:0x{instruction.Opcode:X} at 0x{instruction.Offset:X}");
    }
}
