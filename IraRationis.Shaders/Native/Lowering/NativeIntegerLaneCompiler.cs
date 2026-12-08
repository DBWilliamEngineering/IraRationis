using System.Globalization;
using System.Text;
using IraRationis.Shaders.Native.Dataflow;
using IraRationis.Shaders.Native.Semantics;

namespace IraRationis.Shaders.Native.Lowering;

/// <summary>
/// Integer instruction-to-SSA lowering with explicit caller-supplied register inputs and outputs.
/// This backend requires full EXEC throughout and refuses all lane exchange, memory, stage IO,
/// and unsupported effects. The probe wrapper is NOT a production guest binding layout.
/// </summary>
public static class NativeIntegerLaneCompiler
{
    private const int MaximumInstructions = 2048;
    private const int MaximumValues = 16384;
    private const int MaximumBudget = 65536;

    public static string LowerComputeProbe(ReadOnlySpan<byte> code, int vectorRegisters,
        ReadOnlySpan<int> entryRegisters, ReadOnlySpan<int> outputRegisters, int instructionBudget)
    {
        var body = LowerBody(code, vectorRegisters, entryRegisters, outputRegisters, instructionBudget);
        var source = new StringBuilder(body.Length + 512);
        source.AppendLine("Buffer<uint> Input : register(t0); RWBuffer<uint> Output : register(u0);");
        source.AppendLine("[numthreads(1,1,1)] void main(uint3 id : SV_DispatchThreadID) {");
        source.AppendLine("if(any(id != uint3(0,0,0))) return;");
        for (var index = 0; index < entryRegisters.Length; index++)
        {
            source.AppendLine($"uint {Input(index)}=Input[{index}];");
        }
        source.AppendLine(body);
        source.AppendLine("Output[0]=laneStatus==1u?1u:0u;");
        source.AppendLine("if(laneStatus==1u) {");
        for (var index = 0; index < outputRegisters.Length; index++)
        {
            source.AppendLine($"Output[{index + 1}]={Output(index)};");
        }
        source.AppendLine("} }");
        return source.ToString();
    }

    // Shared inline stage body. Frontends supply the scalar invocation inputs.
    internal static string LowerBody(ReadOnlySpan<byte> code, int vectorRegisters,
        ReadOnlySpan<int> entryRegisters, ReadOnlySpan<int> outputRegisters, int instructionBudget, NativeRasterExports? exports = null)
    {
        if (code.Length > MaximumInstructions * 12 || vectorRegisters is < 1 or > 256
            || entryRegisters.IsEmpty || outputRegisters.IsEmpty || instructionBudget is < 1 or > MaximumBudget)
        {
            throw new ArgumentException("Invalid bounded integer lane compilation contract.");
        }
        var architecturalCount = NativeLaneDecoder.VectorBase + vectorRegisters;
        var registerCount = exports is null ? architecturalCount : NativeLaneDecoder.ExportBase + exports.WordCount;
        ValidateRegisters(entryRegisters, architecturalCount);
        ValidateRegisters(outputRegisters, registerCount);
        var graph = Gfx10BlockGraph.Decode(code);
        if (!graph.HasProgramEnd || graph.Instructions.Length > MaximumInstructions)
        {
            throw new NotSupportedException("Integer lane instruction budget or termination contract refused.");
        }
        exports?.ValidateGraph(graph, vectorRegisters);
        var outputs = outputRegisters.ToArray();
        var instructions = new LaneInstruction[graph.Instructions.Length];
        var effects = new RegisterEffects[instructions.Length];
        for (var index = 0; index < instructions.Length; index++)
        {
            var native = graph.Instructions[index];
            instructions[index] = native.Encoding == Gfx10Encoding.Exp && exports is not null
                ? exports.Decode(native, vectorRegisters)
                : NativeLaneDecoder.Decode(native, vectorRegisters, outputs);
            effects[index] = instructions[index].Effects();
        }
        var ssa = RegisterSsa.Build(graph, registerCount, effects, entryRegisters);
        if (ssa.ValueRegisters.Length > MaximumValues)
        {
            throw new NotSupportedException("Integer lane SSA value budget exceeded.");
        }
        var source = new StringBuilder(4096);
        // Keep the SSA state in the stage entry point. FXC has to lower local array
        // copy-out and early function exits through a switch nested in a loop in the
        // previous emitter. Scalar locals and an explicit terminal status avoid those
        // constructs, while preserving the same SSA edge and budget semantics.
        source.AppendLine("uint laneStatus=0u;");
        for (var index = 0; index < outputs.Length; index++)
        {
            source.AppendLine($"uint {Output(index)}=0u;");
        }
        for (var index = 0; index < ssa.ValueRegisters.Length; index++)
        {
            source.AppendLine($"uint {Value(index)}=0u;");
        }
        for (var index = 0; index < entryRegisters.Length; index++)
        {
            if (entryRegisters[index] == NativeLaneDecoder.Scc)
            {
                source.AppendLine($"if({Input(index)}>1u) {{ laneStatus=2u; }}");
            }
            source.AppendLine($"{Value(ssa.EntryValues[entryRegisters[index]])}={Input(index)};");
        }
        var edges = new Dictionary<(int From, int To), SsaEdge>(ssa.Edges.Length);
        foreach (var edge in ssa.Edges)
        {
            edges.Add((edge.Predecessor, edge.Successor), edge);
        }
        var edgeOrdinal = 0;
        EmitEdge(source, ssa, edges[(-1, 0)], false, ref edgeOrdinal);
        if (graph.Blocks.Length == 1 && graph.Terminators[0].Kind == Gfx10TerminatorKind.End)
        {
            // Straight-line vertex, pixel and compute programs need no interpreter
            // loop or runtime program counter. The budget includes endpgm.
            source.AppendLine($"if(laneStatus==0u && {graph.Instructions.Length}u<={instructionBudget}u) {{");
            EmitBlockInstructions(source, graph.Blocks[0], instructions, ssa);
            source.AppendLine("}");
        }
        else
        {
            EmitControlFlow(source, graph, instructions, ssa, edges, instructionBudget, ref edgeOrdinal);
        }
        return source.ToString();
    }

    private static void EmitControlFlow(StringBuilder source, Gfx10BlockGraph graph,
        LaneInstruction[] instructions, RegisterSsa ssa, Dictionary<(int From, int To), SsaEdge> edges,
        int instructionBudget, ref int edgeOrdinal)
    {
        source.AppendLine("uint laneBlock=0u; uint laneSteps=0u;");
        source.AppendLine($"[loop] while(laneStatus==0u && laneSteps<{instructionBudget}u) {{");
        // Exactly one arm executes per iteration, even when an edge updates laneBlock.
        // Each arm validates its entire instruction cost before applying any effects.
        for (var block = 0; block < graph.Blocks.Length; block++)
        {
            var descriptor = graph.Blocks[block];
            source.AppendLine($"{(block == 0 ? "if" : "else if")}(laneBlock=={block}u) {{");
            source.AppendLine($"if({descriptor.InstructionCount}u>{instructionBudget}u-laneSteps) {{ laneStatus=2u; }} else {{");
            source.AppendLine($"laneSteps+={descriptor.InstructionCount}u;");
            EmitBlockInstructions(source, descriptor, instructions, ssa);
            var terminator = graph.Terminators[block];
            var tail = instructions[terminator.InstructionIndex];
            if (tail.Operation == LaneOperation.Conditional)
            {
                if (terminator.TargetBlock == terminator.FallthroughBlock)
                {
                    EmitEdge(source, ssa, edges[(block, terminator.TargetBlock)], true, ref edgeOrdinal);
                }
                else
                {
                    var input = Value(ssa.Instructions[terminator.InstructionIndex].Inputs[0]);
                    source.AppendLine($"if({input}{(tail.Opcode == 4 ? "==" : "!=")}0u) {{");
                    EmitEdge(source, ssa, edges[(block, terminator.TargetBlock)], true, ref edgeOrdinal);
                    source.AppendLine("} else {");
                    EmitEdge(source, ssa, edges[(block, terminator.FallthroughBlock)], true, ref edgeOrdinal);
                    source.AppendLine("}");
                }
            }
            else if (tail.Operation != LaneOperation.End)
            {
                if (descriptor.FirstSuccessor < 0 || descriptor.SecondSuccessor >= 0)
                {
                    throw new InvalidDataException("Integer lane terminator contract mismatch.");
                }
                EmitEdge(source, ssa, edges[(block, descriptor.FirstSuccessor)], true, ref edgeOrdinal);
            }
            source.AppendLine("} }");
        }
        source.AppendLine("else { laneStatus=2u; } }");
    }

    private static void EmitBlockInstructions(StringBuilder source, Gfx10BasicBlock block,
        LaneInstruction[] instructions, RegisterSsa ssa)
    {
        var end = block.FirstInstruction + block.InstructionCount;
        for (var index = block.FirstInstruction; index < end; index++)
        {
            EmitInstruction(source, instructions[index], ssa.Instructions[index]);
        }
    }

    private static void EmitInstruction(StringBuilder source, LaneInstruction instruction, SsaInstruction ssa)
    {
        var operands = new string[instruction.Operands.Length];
        var read = 0;
        for (var index = 0; index < operands.Length; index++)
        {
            var operand = instruction.Operands[index];
            operands[index] = operand.Register >= 0
                ? Value(ssa.Inputs[read++])
                : "0x" + operand.Constant.ToString("X8", CultureInfo.InvariantCulture) + "u";
        }
        if (read != ssa.Inputs.Length)
        {
            throw new InvalidDataException("SSA operand mapping mismatch.");
        }
        if (instruction.Operation == LaneOperation.End)
        {
            for (var index = 0; index < operands.Length; index++)
            {
                source.AppendLine($"{Output(index)}={operands[index]};");
            }
            source.AppendLine("laneStatus=1u;");
            return;
        }
        if (instruction.Operation == LaneOperation.Export)
        {
            for (var index = 0; index < operands.Length; index++)
            {
                source.AppendLine($"{Value(ssa.Outputs[index])}={operands[index]};");
            }
            return;
        }
        if (instruction.Operation is LaneOperation.NoOperation or LaneOperation.Jump or LaneOperation.Conditional)
        {
            return;
        }
        var a = operands[0];
        var b = operands.Length > 1 ? operands[1] : "0u";
        var c = operands.Length > 2 ? operands[2] : "0u";
        var result = Value(ssa.Outputs[0]);
        var expression = instruction.Operation switch
        {
            LaneOperation.Move => a,
            LaneOperation.Vector => VectorIntegerHlslEmitter.Emit(instruction.VectorOperation, a, b, c),
            LaneOperation.FloatVector => NativeFloatLaneInstruction.Emit(instruction.Opcode, a, b),
            LaneOperation.Scalar => LaneScalarHlsl.Value(instruction.Opcode, a, b, c),
            LaneOperation.Compare => LaneScalarHlsl.Compare(instruction.Opcode, a, b),
            _ => throw new InvalidDataException("Unimplemented lane semantic operation.")
        };
        source.AppendLine($"{result}={expression};");
        if (ssa.Outputs.Length == 2)
        {
            source.AppendLine($"{Value(ssa.Outputs[1])}={LaneScalarHlsl.Condition(instruction.Opcode, a, b, c, result)};");
        }
    }

    private static void EmitEdge(StringBuilder source, RegisterSsa ssa, SsaEdge edge, bool setBlock, ref int edgeOrdinal)
    {
        var target = ssa.Blocks[edge.Successor];
        var ordinal = edgeOrdinal++;
        source.AppendLine("{");
        // Parallel copies: an edge (including a loop backedge) must read all old
        // definitions before writing any destination block parameter.
        for (var index = 0; index < edge.Arguments.Length; index++)
        {
            source.AppendLine($"uint laneEdge{ordinal}_{index}={Value(edge.Arguments[index])};");
        }
        for (var index = 0; index < target.Parameters.Length; index++)
        {
            source.AppendLine($"{Value(target.Parameters[index])}=laneEdge{ordinal}_{index};");
        }
        if (setBlock)
        {
            source.AppendLine($"laneBlock={edge.Successor}u;");
        }
        source.AppendLine("}");
    }

    private static void ValidateRegisters(ReadOnlySpan<int> registers, int registerCount)
    {
        if (registers.Length > registerCount)
        {
            throw new ArgumentException("Too many invocation register bindings.");
        }
        Span<bool> seen = stackalloc bool[registerCount];
        seen.Clear();
        foreach (var register in registers)
        {
            if ((uint)register >= (uint)registerCount || seen[register])
            {
                throw new ArgumentException("Invalid or duplicate invocation register binding.");
            }
            seen[register] = true;
        }
    }

    internal static string Input(int index)
    {
        return "laneInput" + index.ToString(CultureInfo.InvariantCulture);
    }

    internal static string Output(int index)
    {
        return "laneOutput" + index.ToString(CultureInfo.InvariantCulture);
    }

    private static string Value(int index)
    {
        return "laneValue" + index.ToString(CultureInfo.InvariantCulture);
    }
}
