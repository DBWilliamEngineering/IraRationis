/*
 * @file SeparableFilterVectorLowering.cs
 * @description Lowers the vector instructions used in a verified bounded filter to HLSL.
 * @author Damon William
 * @date 2026-12-04
 * @details Tracks initialized VGPRs and asynchronous image results before permitting their use.
 */

using System.Text;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Raster.SeparableFilter.Models;

namespace IraRationis.Shaders.Raster.SeparableFilter;

internal static class SeparableFilterVectorLowering
{
    private const uint FirstVectorSelector = 256;
    private const uint VectorSelectorMask = 511;
    private const uint VectorRegisterMask = 255;
    private const uint EndOfPendingInterpolation = byte.MaxValue;
    private const uint WaitForOneImage = 0xBF8C3F71;
    private const uint WaitForAllImages = 0xBF8C3F70;
    private const uint WaitForScalarLoads = 0xBF8CC07F;
    private const uint SetSamplerClamp = 0xB0000092;
    private const uint ExportPackedColor = 0xF8001C0F;
    private const string LanePrefix = "v";

    internal static string? Emit(int registers, ReadOnlySpan<Gfx10Instruction> prepare,
        ReadOnlySpan<Gfx10Instruction> loop, ReadOnlySpan<Gfx10Instruction> empty, ReadOnlySpan<Gfx10Instruction> tail)
    {
        var packedTapRegisters = (SeparableFilterProgram.MaximumTaps + 1) / 2;
        var source = new StringBuilder();
        source.AppendLine("Texture2D<float4> FilterInput : register(t0); SamplerState FilterSampler : register(s0);");
        source.AppendLine(
            $"cbuffer FilterData : register(b0) {{ float TexelStep; uint TapCount; float SampleLod; float Padding; float4 TapPairs[{packedTapRegisters}]; }};");
        source.AppendLine("""
                          uint HalfTowardZero(float value)
                          {
                              uint bits = f32tof16(value);
                              if (abs(f16tof32(bits)) > abs(value))
                                  bits -= 1u;
                              return bits;
                          }

                          uint PackHalfPair(float first, float second)
                          {
                              return HalfTowardZero(first) | (HalfTowardZero(second) << 16u);
                          }

                          float4 main(float4 position : SV_Position, float4 coordinates : TEXCOORD0) : SV_Target0
                          {
                          """);

        for (var register = 0; register < registers; register++)
        {
            source.AppendLine($"uint {LanePrefix}{register} = 0u;");
        }

        source.AppendLine("if (TapCount != 0u) {");
        var loopDefined = 0U;

        if (!EmitBlock(source, prepare, registers, ref loopDefined, true))
        {
            return null;
        }

        source.AppendLine("""
                          [loop] for (uint tapIndex = 0; tapIndex < TapCount; ++tapIndex)
                          {
                              float4 pair = TapPairs[tapIndex >> 1u];
                              float2 tap = (tapIndex & 1u) == 0u ? pair.xy : pair.zw;
                          """);

        if (!EmitBlock(source, loop, registers, ref loopDefined, sampling: true))
        {
            return null;
        }

        source.AppendLine("} } else {");
        var emptyDefined = 0U;

        if (!EmitBlock(source, empty, registers, ref emptyDefined) || tail.IsEmpty)
        {
            return null;
        }

        source.AppendLine("}");
        var defined = loopDefined & emptyDefined;

        if (!EmitBlock(source, tail[..^1], registers, ref defined) ||
            tail[^1] is not { Encoding: Gfx10Encoding.Exp, Word0: ExportPackedColor } export ||
            export.Word1 >> 16 != 0)
        {
            return null;
        }

        var first = export.Word1 & VectorRegisterMask;
        var second = export.Word1 >> 8;

        if (!IsDefined(first, registers, defined) || !IsDefined(second, registers, defined))
        {
            return null;
        }

        source.AppendLine($"return float4(f16tof32(v{first} & 0xffffu), f16tof32(v{first} >> 16u), " +
                          $"f16tof32(v{second} & 0xffffu), f16tof32(v{second} >> 16u)); }}");

        return source.ToString();
    }

    private static bool EmitBlock(StringBuilder source, ReadOnlySpan<Gfx10Instruction> instructions, int registers,
        ref uint defined, bool setup = false, bool sampling = false)
    {
        Span<byte> interpolation = stackalloc byte[registers];
        interpolation.Fill((byte)EndOfPendingInterpolation);
        Span<uint> pending = stackalloc uint[2];
        pending.Clear();
        var outstanding = 0;
        var lodAvailable = false;

        foreach (var instruction in instructions)
        {
            if (instruction.Flow != Gfx10Flow.Next)
            {
                return false;
            }

            if (setup && instruction.Encoding is Gfx10Encoding.Sop1 or Gfx10Encoding.Sopk or
                    Gfx10Encoding.Smem or Gfx10Encoding.Sopp)
            {
                // The scalar proof has already checked the setup's loads and sampler values.
                lodAvailable = instruction.Word0 switch
                {
                    WaitForScalarLoads => true,
                    SetSamplerClamp => false,
                    _ => lodAvailable
                };

                continue;
            }

            switch (instruction)
            {
                case { Encoding: Gfx10Encoding.Vintrp } when setup:
                    if (!EmitInterpolation(source, instruction, interpolation, ref defined))
                    {
                        return false;
                    }

                    break;

                case { Encoding: Gfx10Encoding.Mimg } when sampling:
                    if (outstanding == pending.Length ||
                        !EmitImage(source, instruction, registers, defined, pending[0] | pending[1], out var written))
                    {
                        return false;
                    }

                    defined &= ~written;
                    pending[outstanding++] = written;

                    break;

                case { Word0: WaitForOneImage or WaitForAllImages } when sampling:
                    var remaining = instruction.Word0 == WaitForOneImage ? 1 : 0;

                    if (outstanding < remaining)
                    {
                        return false;
                    }

                    while (outstanding > remaining)
                    {
                        defined |= pending[0];
                        pending[0] = pending[1];
                        pending[1] = 0;
                        outstanding--;
                    }

                    break;

                case { Word0: 0xBF800000 }:
                    break;

                default:
                    if (!EmitArithmetic(source, instruction, registers, sampling, lodAvailable, pending[0] | pending[1],
                            ref defined))
                    {
                        return false;
                    }

                    break;
            }
        }

        return outstanding == 0 && !interpolation.ContainsAnyExcept((byte)EndOfPendingInterpolation);
    }

    private static bool EmitInterpolation(StringBuilder source, Gfx10Instruction instruction,
        Span<byte> pending, ref uint defined)
    {
        var register = (int)((instruction.Word0 >> 18) & VectorRegisterMask);
        var attribute = (instruction.Word0 >> 10) & 63;
        var component = (byte)((instruction.Word0 >> 8) & 3);
        var barycentric = instruction.Word0 & VectorRegisterMask;

        if (register >= pending.Length || attribute != 0 || component > 1)
        {
            return false;
        }

        if (instruction.Opcode == 0 && barycentric == 0 && pending[register] == EndOfPendingInterpolation)
        {
            pending[register] = component;
            defined &= ~(1U << register);

            return true;
        }

        if (instruction.Opcode != 1 || barycentric != 1 || pending[register] != component)
        {
            return false;
        }

        pending[register] = (byte)EndOfPendingInterpolation;
        defined |= 1U << register;
        source.AppendLine($"v{register} = asuint(coordinates[{component}]);");

        return true;
    }

    private static bool EmitImage(StringBuilder source, Gfx10Instruction instruction, int registers,
        uint defined, uint pending, out uint written)
    {
        written = 0;
        var mask = (instruction.Word0 >> 8) & 15;
        var channelCount = mask == 7 ? 3 : 4;
        var coordinate = instruction.Word1 & VectorRegisterMask;
        var register = (instruction.Word1 >> 8) & VectorRegisterMask;

        // IMAGE_SAMPLE_L, normalized 2D coordinates with explicit LOD, image s4 and sampler s0.
        if (mask is not (7 or 15) || (instruction.Word0 & ~0xF00U) != 0xF0900008U || instruction.Bytes != 8 ||
            instruction.Word1 >> 16 != 1 || register + channelCount > registers ||
            !IsDefined(coordinate, registers, defined) || !IsDefined(coordinate + 1, registers, defined) ||
            !IsDefined(coordinate + 2, registers, defined))
        {
            return false;
        }

        written = ((1U << channelCount) - 1) << (int)register;

        if ((written & pending) != 0)
        {
            return false;
        }

        var sample = $"sampleAt{instruction.Offset}";
        source.AppendLine($"float4 {sample} = FilterInput.SampleLevel(FilterSampler, " +
                          $"float2(asfloat(v{coordinate}), asfloat(v{coordinate + 1})), asfloat(v{coordinate + 2}));");

        for (var channel = 0; channel < channelCount; channel++)
        {
            source.AppendLine($"v{register + channel} = asuint({sample}[{channel}]);");
        }

        return true;
    }

    private static bool EmitArithmetic(StringBuilder source, Gfx10Instruction instruction,
        int registers, bool sampling, bool lodAvailable, uint pending, ref uint defined)
    {
        var register = instruction.Encoding switch
        {
            Gfx10Encoding.Vop1 or Gfx10Encoding.Vop2 => (instruction.Word0 >> 17) & VectorRegisterMask,
            Gfx10Encoding.Vop3 => instruction.Word0 & VectorRegisterMask,
            _ => uint.MaxValue
        };

        if (register >= registers || (pending & (1U << (int)register)) != 0)
        {
            return false;
        }

        var expression = instruction.Encoding switch
        {
            Gfx10Encoding.Vop1 => LowerUnary(instruction, registers, defined, sampling, lodAvailable),
            Gfx10Encoding.Vop2 => LowerBinary(instruction, register, registers, defined, sampling),
            Gfx10Encoding.Vop3 => LowerFma(instruction, registers, defined, sampling),
            _ => null
        };

        if (expression is null)
        {
            return false;
        }

        defined |= 1U << (int)register;
        source.AppendLine($"v{register} = {expression};");

        return true;
    }

    private static string? LowerUnary(Gfx10Instruction instruction, int registers, uint defined, bool sampling,
        bool lodAvailable)
    {
        var selector = instruction.Word0 & VectorSelectorMask;
        var input = selector == 0 && lodAvailable ? "SampleLod" : Operand(selector, registers, defined, sampling);

        if (instruction.Bytes != 4 || input == null)
        {
            return null;
        }

        return instruction.Opcode switch
        {
            1 => $"asuint({input})",
            0x2A => $"asuint(rcp({input}))",
            _ => null
        };
    }

    private static string? LowerBinary(Gfx10Instruction instruction, uint register, int registers, uint defined,
        bool sampling)
    {
        var first = Operand(instruction.Word0 & VectorSelectorMask, registers, defined, sampling);
        var second = Operand(FirstVectorSelector + ((instruction.Word0 >> 9) & VectorRegisterMask), registers, defined,
            sampling);

        if (instruction.Bytes != 4 || first == null || second == null)
        {
            return null;
        }

        return instruction.Opcode switch
        {
            0x03 => $"asuint({first} + {second})",
            0x07 => $"asuint({first} * {second})",
            0x2B when IsDefined(register, registers, defined) =>
                $"asuint(mad({first}, {second}, asfloat(v{register})))",
            0x2F => $"PackHalfPair({first}, {second})",
            _ => null
        };
    }

    private static string? LowerFma(Gfx10Instruction instruction, int registers, uint defined, bool sampling)
    {
        if (instruction is not { Opcode: 0x14B, Bytes: 8 } ||
            (instruction.Word0 & 0xFF00U) != 0 || (instruction.Word1 & 0x18000000U) != 0)
        {
            return null;
        }

        var first = Operand(instruction.Word1 & VectorSelectorMask, registers, defined, sampling);
        var second = Operand((instruction.Word1 >> 9) & VectorSelectorMask, registers, defined, sampling);
        var third = Operand((instruction.Word1 >> 18) & VectorSelectorMask, registers, defined, sampling);

        if (first == null || second == null || third == null)
        {
            return null;
        }

        var negative = instruction.Word1 >> 29;
        first = ApplyNegation(first, negative, 0);
        second = ApplyNegation(second, negative, 1);
        third = ApplyNegation(third, negative, 2);

        return $"asuint(mad({first}, {second}, {third}))";
    }

    private static string ApplyNegation(string value, uint modifiers, int index)
    {
        return (modifiers & (1U << index)) == 0 ? value : $"-({value})";
    }

    private static string? Operand(uint selector, int registers, uint defined, bool sampling)
    {
        if (selector >= FirstVectorSelector)
        {
            var register = selector - FirstVectorSelector;

            return IsDefined(register, registers, defined) ? $"asfloat(v{register})" : null;
        }

        return selector switch
        {
            128 => "0.0f",
            242 => "1.0f",
            16 when sampling => "tap.x",
            17 when sampling => "tap.y",
            22 when sampling => "TexelStep",
            _ => null
        };
    }

    private static bool IsDefined(uint register, int registers, uint defined)
    {
        return register < registers && (defined & (1U << (int)register)) != 0;
    }
}
