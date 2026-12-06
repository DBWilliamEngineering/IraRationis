// /*
//  * @file WaveRegisterCompiler.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Native\WaveRegisterCompiler.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file WaveRegisterCompiler.cs
 * @description Emits bounded shader programs for validating scalar and vector register behavior.
 * @author Damon William
 * @date 2026-12-02
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Text;
using IraRationis.Shaders.Scalar;

namespace IraRationis.Shaders.Native;

/// <summary>
///     A bounded compute adapter for lane-wise GFX10 ALU semantics. Uniform scalar registers and
///     the initial EXEC mask are supplied by the caller. Each lane preserves inactive VGPRs.
///     VCC starts at zero in this authored test ABI; supported compares and mask operations are lowered.
///     LDS, guest memory and stage IO remain refused. Lane exchange is independent of host warp width.
///     This is a differential-test backend, not a translated title-stage binding contract.
/// </summary>
public static class WaveRegisterCompiler
{
    public const int InputHeaderWords = 105;

    public const int OutputHeaderWords = 104;

    private const int MaximumVgprs = 256;

    private const int MaximumInstructions = 1024;

    private const int MaximumSteps = 4096;

    public static string Lower(
        ReadOnlySpan<byte> code,
        bool wave64,
        int vgprs)
    {
        if (vgprs is < 1 or > MaximumVgprs)
        {
            throw new NotSupportedException(message: "Wave register kernel: invalid VGPR count");
        }

        var graph = Gfx10BlockGraph.Decode(executable: code);
        var instructions = graph.Instructions;

        if (instructions.Length > MaximumInstructions || !graph.HasProgramEnd)
        {
            throw new NotSupportedException(message: "Wave register kernel: instruction budget or no reachable endpgm");
        }

        _ = Rdna2EntryPrelude.TrySkip(
            code: code,
            offset: out var preludeBytes);

        var lanes = wave64
            ? 64
            : 32;

        var source = new StringBuilder(
            value: "Buffer<uint> Input : register(t0);\nRWBuffer<uint> Output : register(u0);\n");

        source.AppendLine(handler: $"groupshared uint LaneExchange[{lanes}];");
        source.AppendLine(handler: $"groupshared uint MaskPredicates[{lanes}]; groupshared uint2 MaskBallot;");
        source.AppendLine(handler: $"[numthreads({lanes},1,1)] void main(uint3 groupThreadId:SV_GroupThreadID) {{");

        source.AppendLine(
            handler: $"uint lane=groupThreadId.x; uint scalarRegisters[102]; uint vectorRegisters[{vgprs}];");

        source.AppendLine(
            value:
            "[unroll] for(uint inputScalarIndex=0;inputScalarIndex<102;inputScalarIndex++) scalarRegisters[inputScalarIndex]=Input[inputScalarIndex];");

        source.AppendLine(
            handler:
            $"[unroll] for(uint inputVectorIndex=0;inputVectorIndex<{vgprs};inputVectorIndex++) vectorRegisters[inputVectorIndex]=Input[{InputHeaderWords}+lane*{vgprs}+inputVectorIndex];");

        source.AppendLine(
            handler:
            $"uint scc=Input[102]!=0?1u:0u; uint2 execMask=uint2(Input[103],{(wave64 ? "Input[104]" : "0u")}); bool active=((lane<32u?execMask.x:execMask.y)&(1u<<(lane&31)))!=0u;");

        source.AppendLine(value: "uint2 vccMask=uint2(0u,0u); uint pc=0; bool done=false;");

        // The register oracle uses a uniform PC. Avoid FXC switch-case lowering with
        // groupshared barriers and scoped temporaries. Exactly one arm runs per step.
        source.AppendLine(handler: $"uint step=0u; [loop] while(step<{MaximumSteps}u) {{");
        var firstArm = true;

        foreach (var block in graph.Blocks)
        {
            var first = block.FirstInstruction;
            source.AppendLine(handler: $"{(firstArm ? "if" : "else if")}(pc=={instructions[index: first].Offset}u) {{");
            firstArm = false;
            source.AppendLine(handler: $"if({block.InstructionCount}u>{MaximumSteps}u-step) {{ break; }}");
            source.AppendLine(handler: $"step+={block.InstructionCount}u;");

            for (var index = first; index < first + block.InstructionCount; index++)
            {
                var instruction = instructions[index: index];
                source.AppendLine(value: "{");

                if (instruction.Offset < preludeBytes
                    && instruction.Encoding == Gfx10Encoding.Vop3
                    && instruction.Opcode == 0x180)
                {
                    source.AppendLine(handler: $"pc={instruction.Next}u;");
                }
                else if (LogicalExecLowering.TryEmit(
                             source: source,
                             instruction: instruction,
                             lanes: lanes,
                             vgprs: vgprs))
                {
                    // The lowerer emitted the complete logical wave operation and next PC.
                }
                else
                {
                    switch (instruction.Encoding)
                    {
                        case Gfx10Encoding.Vop1 when instruction.Opcode == 2:
                        case Gfx10Encoding.Vop3 when instruction.Opcode is 0x360 or 0x361:

                            EmitLaneExchange(
                                source: source,
                                instruction: instruction,
                                vgprs: vgprs,
                                lanes: lanes);

                            break;

                        case Gfx10Encoding.Vop1 or Gfx10Encoding.Vop2:

                            EmitVector(
                                source: source,
                                instruction: instruction,
                                vgprs: vgprs);

                            break;

                        case Gfx10Encoding.Vop3:

                            EmitIntegerVop3(
                                source: source,
                                instruction: instruction,
                                vgprs: vgprs);

                            break;

                        default:

                            ScalarFlowCompiler.Emit(
                                source: source,
                                instruction: instruction,
                                provenPcRead: graph.IsProvenPcRead(instructionIndex: index));

                            break;
                    }
                }

                source.AppendLine(value: "}");
            }

            source.AppendLine(value: "}");
        }

        source.AppendLine(value: "else { break; } if(done) break; }");

        source.AppendLine(
            value:
            "if(lane==0){ [unroll] for(uint outputScalarIndex=0;outputScalarIndex<102;outputScalarIndex++) Output[outputScalarIndex]=done?scalarRegisters[outputScalarIndex]:0u; "
            + "Output[102]=done?scc:0u; Output[103]=done?1u:0u; }");

        source.AppendLine(
            handler:
            $"[unroll] for(uint outputVectorIndex=0;outputVectorIndex<{vgprs};outputVectorIndex++) Output[{OutputHeaderWords}+lane*{vgprs}+outputVectorIndex]=done?vectorRegisters[outputVectorIndex]:0u; }}");

        return source.ToString();
    }

    private static void EmitVector(
        StringBuilder source,
        Gfx10Instruction instruction,
        int vgprs)
    {
        var instructionWord = instruction.Word0;

        if (instruction.Encoding == Gfx10Encoding.Vop1 && instruction.Opcode == 0)
        {
            source.AppendLine(handler: $"pc={instruction.Next}u;");

            return;
        }

        var destinationRegister = (int)((instructionWord >> 17) & 255);

        if (destinationRegister >= vgprs)
        {
            throw Unsupported(instruction: instruction);
        }

        var leftOperand = Operand(
            value: instructionWord & 511,
            instruction: instruction,
            vgprs: vgprs);

        source.AppendLine(handler: $"if(active) {{ uint leftOperand={leftOperand};");

        if (instruction.Encoding == Gfx10Encoding.Vop1)
        {
            var expression = instruction.Opcode switch
            {
                1 => "leftOperand", 5 => "asuint((float)asint(leftOperand))", 6 => "asuint((float)leftOperand)",
                0x37 => "~leftOperand", 0x38 => "reversebits(leftOperand)",
                var _ => throw Unsupported(instruction: instruction)
            };

            source.AppendLine(handler: $"vectorRegisters[{destinationRegister}]={expression};");
        }
        else
        {
            var rightRegister = (int)((instructionWord >> 9) & 255);

            if (rightRegister >= vgprs)
            {
                throw Unsupported(instruction: instruction);
            }

            source.AppendLine(handler: $"uint rightOperand=vectorRegisters[{rightRegister}];");

            // Float validation domain is finite normals and zero; NaN/denormal/mode-sensitive operations
            // must gain explicit policy and differential GPU tests before title-stage lowering uses them.
            var floatingExpression = instruction.Opcode switch
            {
                3 => "asfloat(leftOperand)+asfloat(rightOperand)",
                4 => "asfloat(leftOperand)-asfloat(rightOperand)",
                5 => "asfloat(rightOperand)-asfloat(leftOperand)",
                8 => "asfloat(leftOperand)*asfloat(rightOperand)",
                var _ => null
            };

            if (floatingExpression != null)
            {
                source.AppendLine(
                    handler:
                    $"precise float r={floatingExpression}; vectorRegisters[{destinationRegister}]=asuint(r);");
            }
            else
            {
                var expression = instruction.Opcode switch
                {
                    0x11 => "asuint(min(asint(leftOperand),asint(rightOperand)))",
                    0x12 => "asuint(max(asint(leftOperand),asint(rightOperand)))",
                    0x13 => "min(leftOperand,rightOperand)",
                    0x14 => "max(leftOperand,rightOperand)",
                    0x16 => "rightOperand>>(leftOperand&31u)",
                    0x18 => "asuint(asint(rightOperand)>>(leftOperand&31u))",
                    0x1a => "rightOperand<<(leftOperand&31u)",
                    0x1b => "leftOperand&rightOperand",
                    0x1c => "leftOperand|rightOperand",
                    0x1d => "leftOperand^rightOperand",
                    0x1e => "~(leftOperand^rightOperand)",
                    0x25 => "leftOperand+rightOperand",
                    0x26 => "leftOperand-rightOperand",
                    0x27 => "rightOperand-leftOperand",
                    var _ => throw Unsupported(instruction: instruction)
                };

                source.AppendLine(handler: $"vectorRegisters[{destinationRegister}]={expression};");
            }
        }

        source.AppendLine(handler: $"}} pc={instruction.Next}u;");
    }

    private static void EmitLaneExchange(
        StringBuilder source,
        Gfx10Instruction instruction,
        int vgprs,
        int lanes)
    {
        // These operations access lanes regardless of EXEC. All logical lanes execute the
        // same scalar control-flow path in this reference backend; two group barriers keep
        // the exchange independent of the NVIDIA warp width and prevent reuse races.
        var readFirstLane = instruction.Encoding == Gfx10Encoding.Vop1;

        var destination = readFirstLane
            ? (instruction.Word0 >> 17) & 255U
            : instruction.Word0 & 255U;

        var sourceSelector = readFirstLane
            ? instruction.Word0 & 511U
            : instruction.Word1 & 511U;

        var laneSelector = (instruction.Word1 >> 9) & 511U;

        if (readFirstLane
                ? instruction.Bytes != 4
                : instruction.Bytes != 8
                || (instruction.Word0 & 0x0000FF00U) != 0
                || (instruction.Word1 & 0xF8000000U) != 0
                || laneSelector >= ScalarFlowCompiler.Registers)
        {
            throw Unsupported(instruction: instruction);
        }

        if (!readFirstLane && instruction.Opcode == 0x361)
        {
            if (destination >= (uint)vgprs || sourceSelector >= 256)
            {
                throw Unsupported(instruction: instruction);
            }

            var value = Operand(
                value: sourceSelector,
                instruction: instruction,
                vgprs: vgprs);

            source.AppendLine(
                handler: $"if(lane==(scalarRegisters[{laneSelector}]&{lanes - 1}u)) "
                + $"vectorRegisters[{destination}]={value}; pc={instruction.Next}u;");

            return;
        }

        if (destination >= ScalarFlowCompiler.Registers || sourceSelector < 256 || sourceSelector - 256 >= (uint)vgprs)
        {
            throw Unsupported(instruction: instruction);
        }

        source.AppendLine(
            handler: $"LaneExchange[lane]=vectorRegisters[{sourceSelector - 256}]; GroupMemoryBarrierWithGroupSync();");

        if (readFirstLane)
        {
            var high =
                lanes == 64
                    ? "(execMask.y!=0u?32u+firstbitlow(execMask.y):0u)"
                    : "0u";

            source.AppendLine(handler: $"uint selected=execMask.x!=0u?firstbitlow(execMask.x):{high};");
        }
        else
        {
            source.AppendLine(handler: $"uint selected=scalarRegisters[{laneSelector}]&{lanes - 1}u;");
        }

        source.AppendLine(
            handler:
            $"scalarRegisters[{destination}]=LaneExchange[selected]; GroupMemoryBarrierWithGroupSync(); pc={instruction.Next}u;");
    }

    private static void EmitIntegerVop3(
        StringBuilder source,
        Gfx10Instruction instruction,
        int vgprs)
    {
        // VOP3A only. No abs, clamp, omod, neg, literal, or VOP3B carry destinations.
        // Reject these explicitly instead of reinterpreting them as ordinary vector operands.
        var destinationRegister = (int)(instruction.Word0 & 255U);

        if (instruction.Bytes != 8
            || destinationRegister >= vgprs
            || (instruction.Word0 & 0x0000FF00U) != 0
            || (instruction.Word1 & 0xF8000000U) != 0)
        {
            throw Unsupported(instruction: instruction);
        }

        var firstOperand = Operand(
            value: instruction.Word1 & 511U,
            instruction: instruction,
            vgprs: vgprs);

        var secondOperand = Operand(
            value: (instruction.Word1 >> 9) & 511U,
            instruction: instruction,
            vgprs: vgprs);

        var expression = instruction.Opcode switch
        {
            0x169 or 0x16b => "firstOperand*secondOperand",
            0x14a => "(firstOperand&secondOperand)|(~firstOperand&thirdOperand)",
            0x153 => "min(min(firstOperand,secondOperand),thirdOperand)",
            0x156 => "max(max(firstOperand,secondOperand),thirdOperand)",
            0x178 => "firstOperand^secondOperand^thirdOperand",
            0x346 => "(firstOperand<<(secondOperand&31u))+thirdOperand",
            0x347 => "(firstOperand+secondOperand)<<(thirdOperand&31u)",
            var _ => throw Unsupported(instruction: instruction)
        };

        var thirdOperand = instruction.Opcode is 0x169 or 0x16b
            ? "0u"
            : Operand(
                value: (instruction.Word1 >> 18) & 511U,
                instruction: instruction,
                vgprs: vgprs);

        source.AppendLine(
            handler:
            $"if(active) {{ uint firstOperand={firstOperand}; uint secondOperand={secondOperand}; uint thirdOperand={thirdOperand}; vectorRegisters[{destinationRegister}]={expression}; }} pc={instruction.Next}u;");
    }

    private static string Operand(
        uint value,
        Gfx10Instruction instruction,
        int vgprs)
    {
        // Literal and inline constants retain their register bit patterns.
        return value switch
        {
            < 102 => $"scalarRegisters[{value}]",
            >= 128 and <= 192 => $"{value - 128}u",
            >= 193 and <= 208 => $"0x{unchecked(0U - (value - 192)):X8}u",
            240 => "0x3F000000u",
            241 => "0xBF000000u",
            242 => "0x3F800000u",
            243 => "0xBF800000u",
            244 => "0x40000000u",
            245 => "0xC0000000u",
            246 => "0x40800000u",
            247 => "0xC0800000u",
            255 when instruction.Bytes == 8 => $"0x{instruction.Word1:X8}u",
            >= 256 when value - 256 < (uint)vgprs => $"vectorRegisters[{value - 256}]",
            var _ => throw Unsupported(instruction: instruction)
        };
    }

    private static NotSupportedException Unsupported(
        Gfx10Instruction instruction)
    {
        return new NotSupportedException(
            message: $"Wave ALU: {instruction.Encoding}:0x{instruction.Opcode:X} at 0x{instruction.Offset:X}");
    }
}
