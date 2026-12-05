/*
 * @file ScalarFlowCompiler.cs
 * @description Emits shader programs for validating scalar registers, condition codes, and control flow.
 * @author Damon William
 * @date 2026-12-02
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Text;
using IraRationis.Shaders.Native;

namespace IraRationis.Shaders.Scalar;

/// <summary>
///     Emits a bounded compute shader for checking scalar register state, SCC, and control flow.
/// </summary>
public static class ScalarFlowCompiler
{
    public const int TranslatorVersion = 5;
    public const int Registers = 102;
    public const int StatusWord = 103;
    public const int StateWords = 104;
    private const int MaximumInstructions = 1024;
    private const int MaximumSteps = 4096;
    private const int ScalarConditionWord = Registers;
    private const uint OperandSelectorMask = byte.MaxValue;
    private const int SecondOperandShift = 8;
    private const int DestinationShift = 16;
    private const uint DestinationMask = 0x7f;
    private const int ComparisonsPerSignedness = 6;
    private const int FirstBitCompare = 12;
    private const int FirstRegisterPairBitCompare = 14;
    private const int LastBitCompare = 15;
    private const int CompareEqualRegisterPair = 18;
    private const int CompareNotEqualRegisterPair = 19;
    private const int MoveImmediate = 0;
    private const int ConditionalMoveImmediate = 2;
    private const int FirstCompareImmediate = 3;
    private const int FirstUnsignedCompareImmediate = 9;
    private const int LastCompareImmediate = 14;
    private const int AddImmediate = 15;
    private const int MultiplyImmediate = 16;
    private const int ReverseBits = 0xb;

    public static string Lower(ReadOnlySpan<byte> code)
    {
        var graph = Gfx10BlockGraph.Decode(code);
        var instructions = graph.Instructions;

        if (instructions.Length > MaximumInstructions)
        {
            throw new NotSupportedException("SALU flow: instruction limit");
        }

        if (!graph.HasProgramEnd)
        {
            throw new NotSupportedException("SALU flow: no reachable endpgm");
        }

        var source = new StringBuilder();
        source.AppendLine($$"""
                            Buffer<uint> Input : register(t0);
                            RWBuffer<uint> Output : register(u0);
                            [numthreads(1,1,1)] void main() {
                            uint scalarRegisters[{{Registers}}];
                            [unroll] for (uint registerIndex=0; registerIndex<{{Registers}}; registerIndex++) {
                                scalarRegisters[registerIndex]=Input[registerIndex];
                            }
                            uint scc=Input[{{ScalarConditionWord}}]!=0?1u:0u;
                            uint pc=0;
                            bool done=false;
                            uint step=0u;
                            [loop] while (step<{{MaximumSteps}}u) {
                                switch(pc) {
                            """);

        foreach (var block in graph.Blocks)
        {
            var first = block.FirstInstruction;
            source.AppendLine($"case {instructions[first].Offset}u: {{");
            source.AppendLine($"if({block.InstructionCount}u>{MaximumSteps}u-step) {{ step={MaximumSteps}u; break; }}");
            source.AppendLine($"step+={block.InstructionCount}u;");

            for (var index = first; index < first + block.InstructionCount; index++)
            {
                source.AppendLine("{");
                Emit(source, instructions[index], graph.IsProvenPcRead(index));
                source.AppendLine("}");
            }

            source.AppendLine("break; }");
        }

        source.AppendLine($$"""
                                default: { step={{MaximumSteps}}; break; }
                                }
                                if(done) break;
                            }
                            [unroll] for (uint outputRegisterIndex=0; outputRegisterIndex<{{Registers}}; outputRegisterIndex++) {
                                Output[outputRegisterIndex]=done?scalarRegisters[outputRegisterIndex]:0u;
                            }
                            Output[{{ScalarConditionWord}}]=done?scc:0u;
                            Output[{{StatusWord}}]=done?1u:0u;
                            }
                            """);

        return source.ToString();
    }

    internal static void Emit(StringBuilder source, Gfx10Instruction instruction, bool provenPcRead = false)
    {
        var instructionWord = instruction.Word0;

        if (instruction.Encoding == Gfx10Encoding.Sop1 && instruction.Opcode == 0x1f)
        {
            var pair = (instructionWord >> DestinationShift) & DestinationMask;

            if (!provenPcRead || !IsRegisterPair(pair))
            {
                throw Unsupported(instruction);
            }

            // The reference ABI models code addresses as offsets, not host pointers.
            // Leave SCC untouched; the following low/high arithmetic owns its updates.
            source.AppendLine($"scalarRegisters[{pair}]={instruction.Next}u; scalarRegisters[{pair + 1}]=0u;");
            AdvanceProgramCounter(source, instruction);

            return;
        }

        if (instruction.Encoding == Gfx10Encoding.Sop1 && instruction.Opcode == 0x20)
        {
            var pair = instructionWord & OperandSelectorMask;

            if (instruction.Flow != Gfx10Flow.Jump || instruction.Target < 0 || !IsRegisterPair(pair))
            {
                throw Unsupported(instruction);
            }

            // A divergent register value is a failed reference execution. The invalid PC
            // exits the bounded loop with done=false; no successful output is published.
            source.AppendLine($"pc=(scalarRegisters[{pair}]=={instruction.Target}u && scalarRegisters[{pair + 1}]==0u)?{instruction.Target}u:0xffffffffu;");

            return;
        }

        switch (instruction.Encoding)
        {
            case Gfx10Encoding.Sopp:
                switch (instruction.Opcode)
                {
                    case 0:
                    case 0xc:
                    case 0x20:
                    case 0x21:
                    case 0x22:
                    case 0x23:
                        AdvanceProgramCounter(source, instruction);

                        return;

                    case 1:
                        source.AppendLine("done=true;");

                        return;

                    case 2:
                        source.AppendLine($"pc={instruction.Target}u;");

                        return;

                    case 4:
                    case 5:
                        source.AppendLine(
                            $"pc=(scc{(instruction.Opcode == 4 ? "==" : "!=")}0u)?{instruction.Target}u:{instruction.Next}u;");

                        return;

                    default:
                        throw Unsupported(instruction);
                }

            case Gfx10Encoding.Sopc:
                EmitComparison(source, instruction);
                AdvanceProgramCounter(source, instruction);

                return;
        }

        var destinationRegister = (int)((instructionWord >> DestinationShift) & DestinationMask);

        if (destinationRegister >= Registers)
        {
            throw Unsupported(instruction);
        }

        switch (instruction.Encoding)
        {
            case Gfx10Encoding.Sopk:
                EmitImmediate(source, instruction, destinationRegister);

                break;

            case Gfx10Encoding.Sop1 when instruction.Opcode is 4 or 6 or 8:
            {
                var sourceRegister = instructionWord & OperandSelectorMask;

                if (!IsRegisterPair((uint)destinationRegister) || !IsRegisterPair(sourceRegister))
                {
                    throw Unsupported(instruction);
                }

                // Snapshot the entire source before writing either destination dword.
                source.AppendLine($"uint sourceLow=scalarRegisters[{sourceRegister}];");
                source.AppendLine($"uint sourceHigh=scalarRegisters[{sourceRegister + 1}];");

                switch (instruction.Opcode)
                {
                    case 6:
                        source.AppendLine($"if(scc!=0u) {{ scalarRegisters[{destinationRegister}]=sourceLow; " +
                                          $"scalarRegisters[{destinationRegister + 1}]=sourceHigh; }}");

                        break;

                    case 8:
                        source.AppendLine($"scalarRegisters[{destinationRegister}]=~sourceLow; " +
                                          $"scalarRegisters[{destinationRegister + 1}]=~sourceHigh;");
                        source.AppendLine("scc=(~sourceLow|~sourceHigh)!=0u?1u:0u;");

                        break;

                    default:
                        source.AppendLine($"scalarRegisters[{destinationRegister}]=sourceLow; " +
                                          $"scalarRegisters[{destinationRegister + 1}]=sourceHigh;");

                        break;
                }

                break;
            }

            case Gfx10Encoding.Sop1 when instruction.Opcode is 3 or 5 or 7 or ReverseBits:
            {
                var operand = Operand(instructionWord & OperandSelectorMask, instruction);

                switch (instruction.Opcode)
                {
                    case 5:
                        source.AppendLine($"if(scc!=0) scalarRegisters[{destinationRegister}]={operand};");

                        break;

                    case 7:
                        source.AppendLine($"scalarRegisters[{destinationRegister}]=~{operand}; " +
                                          $"scc=scalarRegisters[{destinationRegister}]!=0?1u:0u;");

                        break;

                    case ReverseBits:
                        source.AppendLine($"scalarRegisters[{destinationRegister}]=reversebits({operand});");

                        break;

                    default:
                        source.AppendLine($"scalarRegisters[{destinationRegister}]={operand};");

                        break;
                }

                break;
            }

            case Gfx10Encoding.Sop2
                when instruction.Opcode is 0xb or 0xf or 0x11 or 0x13 or 0x15 or 0x17 or 0x19 or 0x1b or 0x1d:
            {
                var leftOperand = RegisterPairExpression(instructionWord & OperandSelectorMask, instruction);
                var rightOperand =
                    RegisterPairExpression((instructionWord >> SecondOperandShift) & OperandSelectorMask, instruction);

                if (!IsRegisterPair((uint)destinationRegister))
                {
                    throw Unsupported(instruction);
                }

                var expression = instruction.Opcode switch
                {
                    0xb => "scc!=0u?leftOperand:rightOperand",
                    0xf => "leftOperand&rightOperand",
                    0x11 => "leftOperand|rightOperand",
                    0x13 => "leftOperand^rightOperand",
                    0x15 => "leftOperand&~rightOperand",
                    0x17 => "leftOperand|~rightOperand",
                    0x19 => "~(leftOperand&rightOperand)",
                    0x1b => "~(leftOperand|rightOperand)",
                    0x1d => "~(leftOperand^rightOperand)",
                    _ => throw Unsupported(instruction)
                };

                source.AppendLine($"uint2 leftOperand={leftOperand}; uint2 rightOperand={rightOperand};");
                source.AppendLine($"uint2 result={expression};");
                source.AppendLine($"scalarRegisters[{destinationRegister}]=result.x;");
                source.AppendLine($"scalarRegisters[{destinationRegister + 1}]=result.y;");

                if (instruction.Opcode != 0xb)
                {
                    source.AppendLine("scc=(result.x|result.y)!=0u?1u:0u;");
                }

                break;
            }

            case Gfx10Encoding.Sop2 when instruction.Opcode is 0x27 or 0x28:
            {
                var leftOperand = Operand(instructionWord & OperandSelectorMask, instruction);
                var rightOperand = Operand((instructionWord >> SecondOperandShift) & OperandSelectorMask, instruction);

                // Match the CPU workgroup's signed/unsigned bit-field extraction, including
                // zero width and extraction that extends beyond the source DWORD.
                source.AppendLine($"uint bitSource={leftOperand}; uint bitControl={rightOperand};");
                source.AppendLine("uint bitOffset=bitControl&31u; uint bitWidth=min((bitControl>>16)&127u,32u-bitOffset); uint result=0u;");
                source.AppendLine("if(bitWidth!=0u) { uint bitMask=0xffffffffu>>(32u-bitWidth); result=(bitSource>>bitOffset)&bitMask;");

                if (instruction.Opcode == 0x28)
                {
                    source.AppendLine("if((result&(1u<<(bitWidth-1u)))!=0u) { result|=~bitMask; }");
                }

                source.AppendLine($"}} scalarRegisters[{destinationRegister}]=result; scc=result!=0u?1u:0u;");

                break;
            }

            case Gfx10Encoding.Sop2:
            {
                var leftOperand = Operand(instructionWord & OperandSelectorMask, instruction);
                var rightOperand =
                    Operand((instructionWord >> SecondOperandShift) & OperandSelectorMask, instruction);

                source.AppendLine($"uint leftOperand={leftOperand}; uint rightOperand={rightOperand};");

                var expression = instruction.Opcode switch
                {
                    0 or 2 => "leftOperand+rightOperand", 1 or 3 => "leftOperand-rightOperand",
                    4 => "leftOperand+rightOperand+scc", 5 => "leftOperand-rightOperand-scc",
                    6 => "asint(leftOperand)<asint(rightOperand)?leftOperand:rightOperand",
                    7 => "leftOperand<rightOperand?leftOperand:rightOperand",
                    8 => "asint(leftOperand)>asint(rightOperand)?leftOperand:rightOperand",
                    9 => "leftOperand>rightOperand?leftOperand:rightOperand",
                    0xa => "scc!=0?leftOperand:rightOperand", 0xe => "leftOperand&rightOperand",
                    0x10 => "leftOperand|rightOperand", 0x26 => "leftOperand*rightOperand",
                    0x12 => "leftOperand^rightOperand", 0x14 => "leftOperand&~rightOperand",
                    0x16 => "leftOperand|~rightOperand", 0x18 => "~(leftOperand&rightOperand)",
                    0x1a => "~(leftOperand|rightOperand)", 0x1c => "~(leftOperand^rightOperand)",
                    0x1e => "leftOperand<<(rightOperand&31u)",
                    0x20 => "leftOperand>>(rightOperand&31u)", 0x22 => "asuint(asint(leftOperand)>>(rightOperand&31u))",
                    _ => throw Unsupported(instruction)
                };

                source.AppendLine($"uint result={expression}; scalarRegisters[{destinationRegister}]=result;");

                if (instruction.Opcode is not (0xa or 0x26))
                {
                    var condition = instruction.Opcode switch
                    {
                        0 => "result<leftOperand", 1 => "leftOperand<rightOperand",
                        2 => "((~(leftOperand^rightOperand)&(leftOperand^result))&0x80000000u)!=0u",
                        3 => "(((leftOperand^rightOperand)&(leftOperand^result))&0x80000000u)!=0u",
                        4 => "(leftOperand+rightOperand)<leftOperand || result<(leftOperand+rightOperand)",
                        5 => "leftOperand<rightOperand || (leftOperand-rightOperand)<scc",
                        6 => "asint(leftOperand)<asint(rightOperand)", 7 => "leftOperand<rightOperand",
                        8 => "asint(leftOperand)>asint(rightOperand)", 9 => "leftOperand>rightOperand", _ => "result!=0"
                    };

                    source.AppendLine($"scc=({condition})?1u:0u;");
                }

                break;
            }

            case Gfx10Encoding.Smem:
            case Gfx10Encoding.Vop1:
            case Gfx10Encoding.Vop2:
            case Gfx10Encoding.Vopc:
            case Gfx10Encoding.Vop3:
            case Gfx10Encoding.Vop3p:
            case Gfx10Encoding.Vintrp:
            case Gfx10Encoding.Ds:
            case Gfx10Encoding.Mubuf:
            case Gfx10Encoding.Mtbuf:
            case Gfx10Encoding.Mimg:
            case Gfx10Encoding.Exp:
            case Gfx10Encoding.Flat:
            case Gfx10Encoding.Global:
            case Gfx10Encoding.Scratch:
            default:
                throw Unsupported(instruction);
        }

        AdvanceProgramCounter(source, instruction);
    }

    private static void EmitComparison(StringBuilder source, Gfx10Instruction instruction)
    {
        var opcode = instruction.Opcode;
        var leftSelector = instruction.Word0 & OperandSelectorMask;
        var rightSelector = (instruction.Word0 >> SecondOperandShift) & OperandSelectorMask;

        if (opcode is CompareEqualRegisterPair or CompareNotEqualRegisterPair)
        {
            var leftPair = RegisterPairExpression(leftSelector, instruction);
            var rightPair = RegisterPairExpression(rightSelector, instruction);
            var negate = opcode == CompareNotEqualRegisterPair ? "!" : "";

            source.AppendLine($"scc=({negate}all({leftPair}=={rightPair}))?1u:0u;");

            return;
        }

        var rightOperand = Operand(rightSelector, instruction);

        if (opcode is >= FirstBitCompare and <= LastBitCompare)
        {
            var expectedBit = opcode & 1;
            var pair = opcode >= FirstRegisterPairBitCompare;
            var bitOffsetMask = pair ? 63 : 31;
            var selectedWord = pair ? "bitSource[bitOffset>>5]" : "bitSource";
            var operand = pair
                ? RegisterPairExpression(leftSelector, instruction)
                : Operand(leftSelector, instruction);

            source.AppendLine($"uint bitOffset={rightOperand}&{bitOffsetMask}u;");
            source.AppendLine($"{(pair ? "uint2" : "uint")} bitSource={operand};");
            source.AppendLine($"scc=((({selectedWord}>>(bitOffset&31u))&1u)=={expectedBit}u)?1u:0u;");

            return;
        }

        if (opcode >= FirstBitCompare)
        {
            throw Unsupported(instruction);
        }

        var leftOperand = Operand(leftSelector, instruction);
        var comparison = CompareOperator(opcode % ComparisonsPerSignedness);

        if (opcode < ComparisonsPerSignedness)
        {
            leftOperand = $"asint({leftOperand})";
            rightOperand = $"asint({rightOperand})";
        }

        source.AppendLine($"scc=({leftOperand}{comparison}{rightOperand})?1u:0u;");
    }

    private static void EmitImmediate(StringBuilder source, Gfx10Instruction instruction, int destinationRegister)
    {
        var immediate = unchecked((ushort)instruction.Word0);
        var signedImmediate = $"0x{unchecked((uint)(short)immediate):X8}u";
        var register = $"scalarRegisters[{destinationRegister}]";
        var opcode = instruction.Opcode;

        switch (opcode)
        {
            case MoveImmediate:
                source.AppendLine($"{register}={signedImmediate};");

                break;

            case ConditionalMoveImmediate:
                source.AppendLine($"if(scc!=0u) {register}={signedImmediate};");

                break;

            case >= FirstCompareImmediate and <= LastCompareImmediate:
            {
                var signed = opcode < FirstUnsignedCompareImmediate;
                var comparison = CompareOperator((opcode - FirstCompareImmediate) % ComparisonsPerSignedness);
                var leftOperand = signed ? $"asint({register})" : register;
                var rightOperand = signed ? $"asint({signedImmediate})" : $"0x{immediate:X8}u";

                source.AppendLine($"scc=({leftOperand}{comparison}{rightOperand})?1u:0u;");

                break;
            }

            case AddImmediate:
                source.AppendLine($"uint previous={register}; uint immediate={signedImmediate};");
                source.AppendLine("uint sum=previous+immediate;");
                source.AppendLine($"{register}=sum;");
                source.AppendLine("scc=((~(previous^immediate)&(previous^sum))&0x80000000u)!=0u?1u:0u;");

                break;

            case MultiplyImmediate:
                source.AppendLine($"{register}*={signedImmediate};");

                break;

            default:
                throw Unsupported(instruction);
        }
    }

    private static bool IsRegisterPair(uint firstRegister)
    {
        return firstRegister < Registers - 1 && (firstRegister & 1U) == 0;
    }

    private static string RegisterPairExpression(uint firstRegister, Gfx10Instruction instruction)
    {
        if (!IsRegisterPair(firstRegister))
        {
            throw Unsupported(instruction);
        }

        return $"uint2(scalarRegisters[{firstRegister}],scalarRegisters[{firstRegister + 1}])";
    }

    private static string CompareOperator(int relation)
    {
        return relation switch { 0 => "==", 1 => "!=", 2 => ">", 3 => ">=", 4 => "<", _ => "<=" };
    }

    private static string Operand(uint value, Gfx10Instruction instruction)
    {
        return value switch
        {
            < Registers => $"scalarRegisters[{value}]",
            >= 128 and <= 192 => $"{value - 128}u",
            >= 193 and <= 208 => $"0x{unchecked(0U - (value - 192)):X8}u",
            255 when instruction.Bytes == 8 => $"0x{instruction.Word1:X8}u",
            _ => throw Unsupported(instruction)
        };
    }

    private static void AdvanceProgramCounter(StringBuilder source, Gfx10Instruction instruction)
    {
        source.AppendLine($"pc={instruction.Next}u;");
    }

    private static NotSupportedException Unsupported(Gfx10Instruction instruction)
    {
        return new NotSupportedException(
            $"SALU flow: {instruction.Encoding}:0x{instruction.Opcode:X} at 0x{instruction.Offset:X}");
    }
}
