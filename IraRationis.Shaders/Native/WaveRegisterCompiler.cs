// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using IraRationis.Shaders.Scalar;

namespace IraRationis.Shaders.Native;

/// <summary>
///     A bounded compute adapter for lane-wise GFX10 ALU semantics. Uniform scalar registers and
///     the initial EXEC mask are supplied by the caller. Each lane preserves inactive VGPRs.
///     Selected EXEC mutations are lowered; general VCC, LDS, memory and stage IO remain refused.
///     Lane reads/writes use a whole logical workgroup, including both halves of wave64.
///     This is a differential-test backend, not a translated title-stage binding contract.
/// </summary>
public static class WaveRegisterCompiler
{
    public const int InputHeaderWords = 105;
    public const int OutputHeaderWords = 104;
    private const int MaximumVgprs = 256;
    private const int MaximumInstructions = 1024;
    private const int MaximumSteps = 4096;

    public static string Lower(ReadOnlySpan<byte> code, bool wave64, int vgprs)
    {
        if (vgprs is < 1 or > MaximumVgprs)
        {
            throw new NotSupportedException("Wave register kernel: invalid VGPR count");
        }

        var instructions = Gfx10ControlFlow.Decode(code);

        if (instructions.Length > MaximumInstructions || !instructions.Any(static i =>
                i.Encoding == Gfx10Encoding.Sopp && i.Opcode == 1))
        {
            throw new NotSupportedException("Wave register kernel: instruction budget or no reachable endpgm");
        }

        _ = Rdna2EntryPrelude.TrySkip(code, out var preludeBytes);
        var lanes = wave64 ? 64 : 32;
        var s = new StringBuilder("Buffer<uint> Input : register(t0);\nRWBuffer<uint> Output : register(u0);\n");
        s.AppendLine($"groupshared uint LaneExchange[{lanes}];");
        s.AppendLine($"groupshared uint MaskPredicates[{lanes}]; groupshared uint2 MaskBallot;");
        s.AppendLine($"[numthreads({lanes},1,1)] void main(uint3 tid:SV_GroupThreadID) {{");
        s.AppendLine($"uint lane=tid.x; uint s[102]; uint v[{vgprs}];");
        s.AppendLine("[unroll] for(uint j=0;j<102;j++) s[j]=Input[j];");
        s.AppendLine($"[loop] for(uint k=0;k<{vgprs};k++) v[k]=Input[{InputHeaderWords}+lane*{vgprs}+k];");
        s.AppendLine(
            $"uint scc=Input[102]!=0?1u:0u; uint2 execMask=uint2(Input[103],{(wave64 ? "Input[104]" : "0u")}); bool active=(execMask[lane>>5]&(1u<<(lane&31)))!=0u;");
        s.AppendLine("uint pc=0; bool done=false;");
        s.AppendLine($"[loop] for(uint step=0;step<{MaximumSteps};step++) {{ switch(pc) {{");

        foreach (var instruction in instructions)
        {
            s.AppendLine($"case {instruction.Offset}u: {{");

            if (instruction.Offset < preludeBytes && instruction.Encoding == Gfx10Encoding.Vop3
                                                  && instruction.Opcode == 0x180)
            {
                // The existing IRX entry-prelude contract recognizes this inert instruction.
                s.AppendLine($"pc={instruction.Next}u;");
            }
            else if (LogicalExecLowering.TryEmit(s, instruction, lanes, vgprs))
            {
                // The lowerer emitted the complete logical wave operation and next PC.
            }
            else if ((instruction.Encoding == Gfx10Encoding.Vop1 && instruction.Opcode == 2) ||
                     (instruction.Encoding == Gfx10Encoding.Vop3 && instruction.Opcode is 0x360 or 0x361))
            {
                EmitLaneExchange(s, instruction, vgprs, lanes);
            }
            else if (instruction.Encoding is Gfx10Encoding.Vop1 or Gfx10Encoding.Vop2)
            {
                EmitVector(s, instruction, vgprs);
            }
            else if (instruction.Encoding == Gfx10Encoding.Vop3)
            {
                EmitIntegerVop3(s, instruction, vgprs);
            }
            else
            {
                ScalarFlowCompiler.Emit(s, instruction);
            }

            s.AppendLine("break; }");
        }

        s.AppendLine($"default: {{ step={MaximumSteps}; break; }} }} if(done) break; }}");
        s.AppendLine("if(lane==0){ [unroll] for(uint j=0;j<102;j++) Output[j]=done?s[j]:0u; " +
                     "Output[102]=done?scc:0u; Output[103]=done?1u:0u; }");
        s.AppendLine($"[loop] for(uint k=0;k<{vgprs};k++) Output[{OutputHeaderWords}+lane*{vgprs}+k]=done?v[k]:0u; }}");

        return s.ToString();
    }

    private static void EmitVector(StringBuilder s, Gfx10Instruction i, int vgprs)
    {
        var w = i.Word0;

        if (i.Encoding == Gfx10Encoding.Vop1 && i.Opcode == 0)
        {
            s.AppendLine($"pc={i.Next}u;");

            return;
        }

        var d = (int)((w >> 17) & 255);

        if (d >= vgprs)
        {
            throw Unsupported(i);
        }

        var a = Operand(w & 511, i, vgprs);
        s.AppendLine($"if(active) {{ uint a={a};");

        if (i.Encoding == Gfx10Encoding.Vop1)
        {
            var expression = i.Opcode switch
            {
                1 => "a", 5 => "asuint((float)asint(a))", 6 => "asuint((float)a)",
                0x37 => "~a", 0x38 => "reversebits(a)",
                _ => throw Unsupported(i)
            };
            s.AppendLine($"v[{d}]={expression};");
        }
        else
        {
            var b = (int)((w >> 9) & 255);

            if (b >= vgprs)
            {
                throw Unsupported(i);
            }

            s.AppendLine($"uint b=v[{b}];");
            // Float validation domain is finite normals and zero; NaN/denormal/mode-sensitive operations
            // must gain explicit policy and differential GPU tests before title-stage lowering uses them.
            var fp = i.Opcode switch
            {
                3 => "asfloat(a)+asfloat(b)", 4 => "asfloat(a)-asfloat(b)",
                5 => "asfloat(b)-asfloat(a)", 8 => "asfloat(a)*asfloat(b)", _ => null
            };

            if (fp != null)
            {
                s.AppendLine($"precise float r={fp}; v[{d}]=asuint(r);");
            }
            else
            {
                var expression = i.Opcode switch
                {
                    0x11 => "asuint(min(asint(a),asint(b)))", 0x12 => "asuint(max(asint(a),asint(b)))",
                    0x13 => "min(a,b)", 0x14 => "max(a,b)", 0x16 => "b>>(a&31u)",
                    0x18 => "asuint(asint(b)>>(a&31u))", 0x1a => "b<<(a&31u)",
                    0x1b => "a&b", 0x1c => "a|b", 0x1d => "a^b", 0x1e => "~(a^b)",
                    0x25 => "a+b", 0x26 => "a-b", 0x27 => "b-a", _ => throw Unsupported(i)
                };
                s.AppendLine($"v[{d}]={expression};");
            }
        }

        s.AppendLine($"}} pc={i.Next}u;");
    }

    private static void EmitLaneExchange(StringBuilder s, Gfx10Instruction i, int vgprs, int lanes)
    {
        // These operations access lanes regardless of EXEC. All logical lanes execute the
        // same scalar control-flow path in this reference backend; two group barriers keep
        // the exchange independent of the NVIDIA warp width and prevent reuse races.
        var first = i.Encoding == Gfx10Encoding.Vop1;
        var destination = first ? (i.Word0 >> 17) & 255U : i.Word0 & 255U;
        var source = first ? i.Word0 & 511U : i.Word1 & 511U;
        var select = (i.Word1 >> 9) & 511U;

        if (first
                ? i.Bytes != 4
                : i.Bytes != 8 || (i.Word0 & 0x0000FF00U) != 0 ||
                  (i.Word1 & 0xF8000000U) != 0 || select >= ScalarFlowCompiler.Registers)
        {
            throw Unsupported(i);
        }

        if (!first && i.Opcode == 0x361)
        {
            if (destination >= (uint)vgprs || source >= 256)
            {
                throw Unsupported(i);
            }

            var value = Operand(source, i, vgprs);
            s.AppendLine($"if(lane==(s[{select}]&{lanes - 1}u)) v[{destination}]={value}; pc={i.Next}u;");

            return;
        }

        if (destination >= ScalarFlowCompiler.Registers || source < 256 || source - 256 >= (uint)vgprs)
        {
            throw Unsupported(i);
        }

        s.AppendLine($"LaneExchange[lane]=v[{source - 256}]; GroupMemoryBarrierWithGroupSync();");

        if (first)
        {
            var high = lanes == 64 ? "(execMask.y!=0u?32u+firstbitlow(execMask.y):0u)" : "0u";
            s.AppendLine($"uint selected=execMask.x!=0u?firstbitlow(execMask.x):{high};");
        }
        else
        {
            s.AppendLine($"uint selected=s[{select}]&{lanes - 1}u;");
        }

        s.AppendLine($"s[{destination}]=LaneExchange[selected]; GroupMemoryBarrierWithGroupSync(); pc={i.Next}u;");
    }

    private static void EmitIntegerVop3(StringBuilder s, Gfx10Instruction i, int vgprs)
    {
        // VOP3A only. No abs, clamp, omod, neg, literal, or VOP3B carry destinations.
        // Reject these explicitly instead of reinterpreting them as ordinary vector operands.
        var d = (int)(i.Word0 & 255U);

        if (i.Bytes != 8 || d >= vgprs || (i.Word0 & 0x0000FF00U) != 0 || (i.Word1 & 0xF8000000U) != 0)
        {
            throw Unsupported(i);
        }

        var a = Operand(i.Word1 & 511U, i, vgprs);
        var b = Operand((i.Word1 >> 9) & 511U, i, vgprs);
        var expression = i.Opcode switch
        {
            0x169 or 0x16b => "a*b",
            0x14a => "(a&b)|(~a&c)",
            0x153 => "min(min(a,b),c)",
            0x156 => "max(max(a,b),c)",
            0x178 => "a^b^c",
            0x346 => "(a<<(b&31u))+c",
            0x347 => "(a+b)<<(c&31u)",
            _ => throw Unsupported(i)
        };
        var c = i.Opcode is 0x169 or 0x16b ? "0u" : Operand((i.Word1 >> 18) & 511U, i, vgprs);
        s.AppendLine($"if(active) {{ uint a={a}; uint b={b}; uint c={c}; v[{d}]={expression}; }} pc={i.Next}u;");
    }

    private static string Operand(uint value, Gfx10Instruction i, int vgprs)
    {
        // Literal and inline constants are register bit patterns, not a numerical cast.
        return value switch
        {
            < 102 => $"s[{value}]",
            >= 128 and <= 192 => $"{value - 128}u",
            >= 193 and <= 208 => $"0x{unchecked(0U - (value - 192)):X8}u",
            240 => "0x3F000000u", 241 => "0xBF000000u", 242 => "0x3F800000u", 243 => "0xBF800000u",
            244 => "0x40000000u", 245 => "0xC0000000u", 246 => "0x40800000u", 247 => "0xC0800000u",
            255 when i.Bytes == 8 => $"0x{i.Word1:X8}u",
            >= 256 when value - 256 < (uint)vgprs => $"v[{value - 256}]",
            _ => throw Unsupported(i)
        };
    }

    private static NotSupportedException Unsupported(Gfx10Instruction i)
    {
        return new NotSupportedException($"Wave ALU: {i.Encoding}:0x{i.Opcode:X} at 0x{i.Offset:X}");
    }
}
