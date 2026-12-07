// /*
//  * @file ScalarFlowCompiler.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Scalar\ScalarFlowCompiler.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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
using IraRationis.Shaders.Native.Semantics;

namespace IraRationis.Shaders.Scalar;

/// <summary>
///     Emits a bounded compute shader for checking scalar register state, SCC, and control flow.
/// </summary>
public static class ScalarFlowCompiler
{
    public const int TranslatorVersion = 6;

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

    public static string Lower(
        ReadOnlySpan<byte> code)
    {
        var graph = Gfx10BlockGraph.Decode(executable: code);
        var instructions = graph.Instructions;

        if (instructions.Length > MaximumInstructions)
        {
            throw new NotSupportedException(message: "SALU flow: instruction limit");
        }

        if (!graph.HasProgramEnd)
        {
            throw new NotSupportedException(message: "SALU flow: no reachable endpgm");
        }

        var source = new StringBuilder();

        source.AppendLine(
            handler: $$"""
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
            source.AppendLine(handler: $"case {instructions[index: first].Offset}u: {{");

            source.AppendLine(
                handler: $"if({block.InstructionCount}u>{MaximumSteps}u-step) {{ step={MaximumSteps}u; break; }}");

            source.AppendLine(handler: $"step+={block.InstructionCount}u;");

            for (var index = first; index < first + block.InstructionCount; index++)
            {
                source.AppendLine(value: "{");

                Emit(
                    source: source,
                    instruction: instructions[index: index],
                    provenPcRead: graph.IsProvenPcRead(instructionIndex: index));

                source.AppendLine(value: "}");
            }

            source.AppendLine(value: "break; }");
        }

        source.AppendLine(
            handler: $$"""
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

    internal static void Emit(
        StringBuilder source,
        Gfx10Instruction instruction,
        bool provenPcRead = false)
    {
        if (ScalarMaskInstruction.IsOpcode(instruction: instruction))
        {
            if (!ScalarMaskInstruction.TryDecode(
                    native: instruction,
                    result: out var mask)
                || !mask.TryEmit(
                    source: source,
                    logicalWave: false,
                    lanes: 64))
            {
                throw Unsupported(instruction: instruction);
            }

            return;
        }

        var instructionWord = instruction.Word0;

        if (instruction.Encoding == Gfx10Encoding.Sop1 && instruction.Opcode == 0x1f)
        {
            var pair = (instructionWord >> DestinationShift) & DestinationMask;

            if (!provenPcRead || !IsRegisterPair(firstRegister: pair))
            {
                throw Unsupported(instruction: instruction);
            }

            // The reference ABI models code addresses as offsets, not host pointers.
            // Leave SCC untouched; the following low/high arithmetic owns its updates.
            source.AppendLine(handler: $"scalarRegisters[{pair}]={instruction.Next}u; scalarRegisters[{pair + 1}]=0u;");

            AdvanceProgramCounter(
                source: source,
                instruction: instruction);

            return;
        }

        if (instruction.Encoding == Gfx10Encoding.Sop1 && instruction.Opcode == 0x20)
        {
            var pair = instructionWord & OperandSelectorMask;

            if (instruction.Flow != Gfx10Flow.Jump || instruction.Target < 0 || !IsRegisterPair(firstRegister: pair))
            {
                throw Unsupported(instruction: instruction);
            }

            // A divergent register value is a failed reference execution. The invalid PC
            // exits the bounded loop with done=false; no successful output is published.
            source.AppendLine(
                handler:
                $"pc=(scalarRegisters[{pair}]=={instruction.Target}u && scalarRegisters[{pair + 1}]==0u)?{instruction.Target}u:0xffffffffu;");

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

                        AdvanceProgramCounter(
                            source: source,
                            instruction: instruction);

                        return;

                    case 1:

                        source.AppendLine(value: "done=true;");

                        return;

                    case 2:

                        source.AppendLine(handler: $"pc={instruction.Target}u;");

                        return;

                    case 4:
                    case 5:

                        source.AppendLine(
                            handler:
                            $"pc=(scc{(instruction.Opcode == 4 ? "==" : "!=")}0u)?{instruction.Target}u:{instruction.Next}u;");

                        return;

                    default:

                        throw Unsupported(instruction: instruction);
                }

            case Gfx10Encoding.Sopc:

                EmitComparison(
                    source: source,
                    instruction: instruction);

                AdvanceProgramCounter(
                    source: source,
                    instruction: instruction);

                return;
        }

        var destinationRegister = (int)((instructionWord >> DestinationShift) & DestinationMask);

        if (destinationRegister >= Registers)
        {
            throw Unsupported(instruction: instruction);
        }

        switch (instruction.Encoding)
        {
            case Gfx10Encoding.Sopk:

                EmitImmediate(
                    source: source,
                    instruction: instruction,
                    destinationRegister: destinationRegister);

                break;

            case Gfx10Encoding.Sop1 when instruction.Opcode is 4 or 6 or 8:

            {
                var sourceRegister = instructionWord & OperandSelectorMask;

                if (!IsRegisterPair(firstRegister: (uint)destinationRegister)
                    || !IsRegisterPair(firstRegister: sourceRegister))
                {
                    throw Unsupported(instruction: instruction);
                }

                // Snapshot the entire source before writing either destination dword.
                source.AppendLine(handler: $"uint sourceLow=scalarRegisters[{sourceRegister}];");
                source.AppendLine(handler: $"uint sourceHigh=scalarRegisters[{sourceRegister + 1}];");

                switch (instruction.Opcode)
                {
                    case 6:

                        source.AppendLine(
                            handler: $"if(scc!=0u) {{ scalarRegisters[{destinationRegister}]=sourceLow; "
                            + $"scalarRegisters[{destinationRegister + 1}]=sourceHigh; }}");

                        break;

                    case 8:

                        source.AppendLine(
                            handler: $"scalarRegisters[{destinationRegister}]=~sourceLow; "
                            + $"scalarRegisters[{destinationRegister + 1}]=~sourceHigh;");

                        source.AppendLine(value: "scc=(~sourceLow|~sourceHigh)!=0u?1u:0u;");

                        break;

                    default:

                        source.AppendLine(
                            handler: $"scalarRegisters[{destinationRegister}]=sourceLow; "
                            + $"scalarRegisters[{destinationRegister + 1}]=sourceHigh;");

                        break;
                }

                break;
            }

            case Gfx10Encoding.Sop1 when instruction.Opcode is 3 or 5 or 7 or ReverseBits:

            {
                var operand = Operand(
                    value: instructionWord & OperandSelectorMask,
                    instruction: instruction);

                switch (instruction.Opcode)
                {
                    case 5:

                        source.AppendLine(handler: $"if(scc!=0) scalarRegisters[{destinationRegister}]={operand};");

                        break;

                    case 7:

                        source.AppendLine(
                            handler: $"scalarRegisters[{destinationRegister}]=~{operand}; "
                            + $"scc=scalarRegisters[{destinationRegister}]!=0?1u:0u;");

                        break;

                    case ReverseBits:

                        source.AppendLine(handler: $"scalarRegisters[{destinationRegister}]=reversebits({operand});");

                        break;

                    default:

                        source.AppendLine(handler: $"scalarRegisters[{destinationRegister}]={operand};");

                        break;
                }

                break;
            }

            case Gfx10Encoding.Sop2
                when instruction.Opcode is 0xb or 0xf or 0x11 or 0x13 or 0x15 or 0x17 or 0x19 or 0x1b or 0x1d:

            {
                var leftOperand = RegisterPairExpression(
                    firstRegister: instructionWord & OperandSelectorMask,
                    instruction: instruction);

                var rightOperand =
                    RegisterPairExpression(
                        firstRegister: (instructionWord >> SecondOperandShift) & OperandSelectorMask,
                        instruction: instruction);

                if (!IsRegisterPair(firstRegister: (uint)destinationRegister))
                {
                    throw Unsupported(instruction: instruction);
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
                    var _ => throw Unsupported(instruction: instruction)
                };

                source.AppendLine(handler: $"uint2 leftOperand={leftOperand}; uint2 rightOperand={rightOperand};");
                source.AppendLine(handler: $"uint2 result={expression};");
                source.AppendLine(handler: $"scalarRegisters[{destinationRegister}]=result.x;");
                source.AppendLine(handler: $"scalarRegisters[{destinationRegister + 1}]=result.y;");

                if (instruction.Opcode != 0xb)
                {
                    source.AppendLine(value: "scc=(result.x|result.y)!=0u?1u:0u;");
                }

                break;
            }

            case Gfx10Encoding.Sop2 when instruction.Opcode is ScalarPairShift.Left
                or ScalarPairShift.LogicalRight
                or ScalarPairShift.ArithmeticRight:

            {
                if (!IsRegisterPair(firstRegister: (uint)destinationRegister))
                {
                    throw Unsupported(instruction: instruction);
                }

                var pair = RegisterPairExpression(
                    firstRegister: instructionWord & OperandSelectorMask,
                    instruction: instruction);

                var count = Operand(
                    value: (instructionWord >> SecondOperandShift) & OperandSelectorMask,
                    instruction: instruction);

                ScalarPairShift.Emit(
                    source: source,
                    opcode: instruction.Opcode,
                    pair: pair,
                    count: count);

                source.AppendLine(handler: $"scalarRegisters[{destinationRegister}]=result.x;");
                source.AppendLine(handler: $"scalarRegisters[{destinationRegister + 1}]=result.y;");

                break;
            }

            case Gfx10Encoding.Sop2 when instruction.Opcode is 0x27 or 0x28:

            {
                var leftOperand = Operand(
                    value: instructionWord & OperandSelectorMask,
                    instruction: instruction);

                var rightOperand = Operand(
                    value: (instructionWord >> SecondOperandShift) & OperandSelectorMask,
                    instruction: instruction);

                // Match the CPU workgroup's signed/unsigned bit-field extraction, including
                // zero width and extraction that extends beyond the source DWORD.
                source.AppendLine(handler: $"uint bitSource={leftOperand}; uint bitControl={rightOperand};");

                source.AppendLine(
                    value:
                    "uint bitOffset=bitControl&31u; uint bitWidth=min((bitControl>>16)&127u,32u-bitOffset); uint result=0u;");

                source.AppendLine(
                    value:
                    "if(bitWidth!=0u) { uint bitMask=0xffffffffu>>(32u-bitWidth); result=(bitSource>>bitOffset)&bitMask;");

                if (instruction.Opcode == 0x28)
                {
                    source.AppendLine(value: "if((result&(1u<<(bitWidth-1u)))!=0u) { result|=~bitMask; }");
                }

                source.AppendLine(handler: $"}} scalarRegisters[{destinationRegister}]=result; scc=result!=0u?1u:0u;");

                break;
            }

            case Gfx10Encoding.Sop2:

            {
                var leftOperand = Operand(
                    value: instructionWord & OperandSelectorMask,
                    instruction: instruction);

                var rightOperand =
                    Operand(
                        value: (instructionWord >> SecondOperandShift) & OperandSelectorMask,
                        instruction: instruction);

                source.AppendLine(handler: $"uint leftOperand={leftOperand}; uint rightOperand={rightOperand};");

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
                    var _ => throw Unsupported(instruction: instruction)
                };

                source.AppendLine(handler: $"uint result={expression}; scalarRegisters[{destinationRegister}]=result;");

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
                        8 => "asint(leftOperand)>asint(rightOperand)", 9 => "leftOperand>rightOperand",
                        var _ => "result!=0"
                    };

                    source.AppendLine(handler: $"scc=({condition})?1u:0u;");
                }

                break;
            }

            case Gfx10Encoding.Smem:
            case Gfx10Encoding.Vop1:
            case Gfx10Encoding.Vop2:
            case Gfx10Encoding.Vopc:
            case Gfx10Encoding.Vop3:
            case Gfx10Encoding.Vop3P:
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

                throw Unsupported(instruction: instruction);
        }

        AdvanceProgramCounter(
            source: source,
            instruction: instruction);
    }

    private static void EmitComparison(
        StringBuilder source,
        Gfx10Instruction instruction)
    {
        var opcode = instruction.Opcode;
        var leftSelector = instruction.Word0 & OperandSelectorMask;
        var rightSelector = (instruction.Word0 >> SecondOperandShift) & OperandSelectorMask;

        if (opcode is CompareEqualRegisterPair or CompareNotEqualRegisterPair)
        {
            var leftPair = RegisterPairExpression(
                firstRegister: leftSelector,
                instruction: instruction);

            var rightPair = RegisterPairExpression(
                firstRegister: rightSelector,
                instruction: instruction);

            var negate = opcode == CompareNotEqualRegisterPair
                ? "!"
                : string.Empty;

            source.AppendLine(handler: $"scc=({negate}all({leftPair}=={rightPair}))?1u:0u;");

            return;
        }

        var rightOperand = Operand(
            value: rightSelector,
            instruction: instruction);

        if (opcode is >= FirstBitCompare and <= LastBitCompare)
        {
            var expectedBit = opcode & 1;
            var pair = opcode >= FirstRegisterPairBitCompare;

            var bitOffsetMask = pair
                ? 63
                : 31;

            var selectedWord = pair
                ? "bitSource[bitOffset>>5]"
                : "bitSource";

            var operand = pair
                ? RegisterPairExpression(
                    firstRegister: leftSelector,
                    instruction: instruction)
                : Operand(
                    value: leftSelector,
                    instruction: instruction);

            source.AppendLine(handler: $"uint bitOffset={rightOperand}&{bitOffsetMask}u;");
            source.AppendLine(handler: $"{(pair ? "uint2" : "uint")} bitSource={operand};");
            source.AppendLine(handler: $"scc=((({selectedWord}>>(bitOffset&31u))&1u)=={expectedBit}u)?1u:0u;");

            return;
        }

        if (opcode >= FirstBitCompare)
        {
            throw Unsupported(instruction: instruction);
        }

        var leftOperand = Operand(
            value: leftSelector,
            instruction: instruction);

        var comparison = CompareOperator(relation: opcode % ComparisonsPerSignedness);

        if (opcode < ComparisonsPerSignedness)
        {
            leftOperand = $"asint({leftOperand})";
            rightOperand = $"asint({rightOperand})";
        }

        source.AppendLine(handler: $"scc=({leftOperand}{comparison}{rightOperand})?1u:0u;");
    }

    private static void EmitImmediate(
        StringBuilder source,
        Gfx10Instruction instruction,
        int destinationRegister)
    {
        var immediate = unchecked((ushort)instruction.Word0);
        var signedImmediate = $"0x{unchecked((uint)(short)immediate):X8}u";
        var register = $"scalarRegisters[{destinationRegister}]";
        var opcode = instruction.Opcode;

        switch (opcode)
        {
            case MoveImmediate:

                source.AppendLine(handler: $"{register}={signedImmediate};");

                break;

            case ConditionalMoveImmediate:

                source.AppendLine(handler: $"if(scc!=0u) {register}={signedImmediate};");

                break;

            case >= FirstCompareImmediate and <= LastCompareImmediate:

            {
                var signed = opcode < FirstUnsignedCompareImmediate;
                var comparison = CompareOperator(relation: (opcode - FirstCompareImmediate) % ComparisonsPerSignedness);

                var leftOperand = signed
                    ? $"asint({register})"
                    : register;

                var rightOperand = signed
                    ? $"asint({signedImmediate})"
                    : $"0x{immediate:X8}u";

                source.AppendLine(handler: $"scc=({leftOperand}{comparison}{rightOperand})?1u:0u;");

                break;
            }

            case AddImmediate:

                source.AppendLine(handler: $"uint previous={register}; uint immediate={signedImmediate};");
                source.AppendLine(value: "uint sum=previous+immediate;");
                source.AppendLine(handler: $"{register}=sum;");
                source.AppendLine(value: "scc=((~(previous^immediate)&(previous^sum))&0x80000000u)!=0u?1u:0u;");

                break;

            case MultiplyImmediate:

                source.AppendLine(handler: $"{register}*={signedImmediate};");

                break;

            default:

                throw Unsupported(instruction: instruction);
        }
    }

    private static bool IsRegisterPair(
        uint firstRegister)
    {
        return firstRegister < Registers - 1 && (firstRegister & 1U) == 0;
    }

    private static string RegisterPairExpression(
        uint firstRegister,
        Gfx10Instruction instruction)
    {
        if (!IsRegisterPair(firstRegister: firstRegister))
        {
            throw Unsupported(instruction: instruction);
        }

        return $"uint2(scalarRegisters[{firstRegister}],scalarRegisters[{firstRegister + 1}])";
    }

    private static string CompareOperator(
        int relation)
    {
        return relation switch { 0 => "==", 1 => "!=", 2 => ">", 3 => ">=", 4 => "<", var _ => "<=" };
    }

    private static string Operand(
        uint value,
        Gfx10Instruction instruction)
    {
        return value switch
        {
            < Registers => $"scalarRegisters[{value}]",
            >= 128 and <= 192 => $"{value - 128}u",
            >= 193 and <= 208 => $"0x{unchecked(0U - (value - 192)):X8}u",
            255 when instruction.Bytes == 8 => $"0x{instruction.Word1:X8}u",
            var _ => throw Unsupported(instruction: instruction)
        };
    }

    private static void AdvanceProgramCounter(
        StringBuilder source,
        Gfx10Instruction instruction)
    {
        source.AppendLine(handler: $"pc={instruction.Next}u;");
    }

    private static NotSupportedException Unsupported(
        Gfx10Instruction instruction)
    {
        return new NotSupportedException(
            message: $"SALU flow: {instruction.Encoding}:0x{instruction.Opcode:X} at 0x{instruction.Offset:X}");
    }
}
