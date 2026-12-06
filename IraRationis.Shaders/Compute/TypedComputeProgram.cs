// /*
//  * @file TypedComputeProgram.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\TypedComputeProgram.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Text;
using IraRationis.Shaders.Compute.Models;
using IraRationis.Shaders.Scalar;

namespace IraRationis.Shaders.Compute;

/// <summary>
///     An independently authored compute IR, not a decoder for console instructions.
///     Typed four-lane registers, explicit block edges, bounded execution and packed IO.
///     Branches inspect lane X of an unsigned mask; comparisons produce 0 or 1 per lane.
///     The final state word is 1 on return, 0 when the block budget is exhausted.
/// </summary>
public sealed class TypedComputeProgram
{
    public const int StateWords = ScalarReferenceExecutor.StateWords;

    public const int StatusWord = StateWords - 1;

    public const int MaximumRegisters = 24;

    public const int MaximumBlocks = 32;

    public const int MaximumInstructions = 256;

    public const int MaximumBlockBudget = 128;

    private const string LaneNames = "xyzw";

    private readonly ComputeBlock[] _blocks;

    private readonly int[] _inputs;

    private readonly int[] _outputs;

    private readonly ComputeValueKind[] _registers;

    public TypedComputeProgram(
        IReadOnlyList<ComputeValueKind> registers,
        IReadOnlyList<ComputeBlock> blocks,
        IReadOnlyList<int> inputs,
        IReadOnlyList<int> outputs,
        int blockBudget)
    {
        ArgumentNullException.ThrowIfNull(argument: registers);
        ArgumentNullException.ThrowIfNull(argument: blocks);
        ArgumentNullException.ThrowIfNull(argument: inputs);
        ArgumentNullException.ThrowIfNull(argument: outputs);

        if (registers.Count is < 1 or > MaximumRegisters
            || blocks.Count is < 1 or > MaximumBlocks
            || inputs.Count > registers.Count
            || outputs.Count > registers.Count
            || blockBudget is < 1 or > MaximumBlockBudget)
        {
            throw new ArgumentException(message: "Typed compute program exceeds its declared bounds.");
        }

        _registers = registers.ToArray();
        _inputs = inputs.ToArray();
        _outputs = outputs.ToArray();
        BlockBudget = blockBudget;
        _blocks = new ComputeBlock[blocks.Count];

        if (_registers.Any(predicate: static kind => kind is not (ComputeValueKind.UInt32 or ComputeValueKind.Float32)))
        {
            throw new ArgumentException(message: "Unknown compute register type.");
        }

        ValidateBindings(bindings: _inputs);
        ValidateBindings(bindings: _outputs);

        var count = 0;

        for (var index = 0; index < blocks.Count; index++)
        {
            var block = blocks[index: index];

            ArgumentNullException.ThrowIfNull(argument: block);
            ArgumentNullException.ThrowIfNull(argument: block.Instructions);

            if (block.Instructions.Count > MaximumInstructions - count)
            {
                throw new ArgumentException(message: "Typed compute instruction budget exceeded.");
            }

            var instructions = block.Instructions.ToArray();

            foreach (var instruction in instructions)
            {
                ValidateInstruction(instruction: instruction);
            }

            ValidateTerminator(terminator: block.Terminator);

            _blocks[index] = new ComputeBlock(
                Instructions: instructions,
                Terminator: block.Terminator);

            count += instructions.Length;
        }

        InstructionCount = count;

        ValidateReachability();
    }

    public int BlockCount
    {
        get
        {
            return _blocks.Length;
        }
    }

    public int RegisterCount
    {
        get
        {
            return _registers.Length;
        }
    }

    public int BlockBudget
    {
        get;
    }

    public int InstructionCount
    {
        get;
    }

    private ComputeValueKind Kind(
        int register)
    {
        if ((uint)register >= (uint)_registers.Length)
        {
            throw new ArgumentException(message: "Compute register is out of range.");
        }

        return _registers[register];
    }

    private void ValidateBindings(
        int[] bindings)
    {
        var seen = new HashSet<int>();

        foreach (var register in bindings)
        {
            _ = Kind(register: register);

            if (!seen.Add(item: register))
            {
                throw new ArgumentException(message: "Duplicate compute IO binding.");
            }
        }
    }

    private void ValidateInstruction(
        ComputeInstruction instruction)
    {
        var kind = Kind(register: instruction.Destination);

        switch (instruction.Operation)
        {
            case ComputeOperation.Constant:

                return;

            case ComputeOperation.Copy:
            case ComputeOperation.Swizzle:

                if (Kind(register: instruction.Left) != kind
                    || (instruction.Operation == ComputeOperation.Swizzle
                        && (instruction.Literal.X > 3
                            || instruction.Literal.Y > 3
                            || instruction.Literal.Z > 3
                            || instruction.Literal.W > 3)))
                {
                    throw new ArgumentException(message: "Invalid copy or swizzle.");
                }

                return;

            case ComputeOperation.Bitcast:

                if (Kind(register: instruction.Left) == kind)
                {
                    throw new ArgumentException(message: "Bitcast must change register type.");
                }

                return;

            case ComputeOperation.LessThan:
            case ComputeOperation.Equal:

                if (kind != ComputeValueKind.UInt32
                    || Kind(register: instruction.Left) != Kind(register: instruction.Right))
                {
                    throw new ArgumentException(message: "Comparison requires matching operands and an unsigned mask.");
                }

                return;

            case ComputeOperation.Select:

                if (Kind(register: instruction.Mask) != ComputeValueKind.UInt32
                    || Kind(register: instruction.Left) != kind
                    || Kind(register: instruction.Right) != kind)
                {
                    throw new ArgumentException(message: "Select requires a mask and matching values.");
                }

                return;

            case ComputeOperation.And:
            case ComputeOperation.Or:
            case ComputeOperation.Xor:

                if (kind != ComputeValueKind.UInt32)
                {
                    throw new ArgumentException(message: "Bitwise operation requires unsigned operands.");
                }

                break;

            case ComputeOperation.Add:
            case ComputeOperation.Subtract:
            case ComputeOperation.Multiply:

                break;

            default:

                throw new ArgumentException(message: "Unknown compute operation.");
        }

        if (Kind(register: instruction.Left) != kind || Kind(register: instruction.Right) != kind)
        {
            throw new ArgumentException(message: "Compute operand type mismatch.");
        }
    }

    private void ValidateTerminator(
        ComputeTerminator terminator)
    {
        if (terminator.Transfer == ComputeTransfer.Return)
        {
            return;
        }

        if ((uint)terminator.Target >= (uint)_blocks.Length)
        {
            throw new ArgumentException(message: "Invalid compute block target.");
        }

        if (terminator.Transfer == ComputeTransfer.Jump)
        {
            return;
        }

        if (terminator.Transfer != ComputeTransfer.Branch
            || (uint)terminator.Alternative >= (uint)_blocks.Length
            || Kind(register: terminator.Condition) != ComputeValueKind.UInt32)
        {
            throw new ArgumentException(message: "Invalid compute branch.");
        }
    }

    private void ValidateReachability()
    {
        var seen = new bool[_blocks.Length];
        var pending = new Queue<int>();
        var returns = false;

        seen[0] = true;
        pending.Enqueue(item: 0);

        void Visit(
            int target)
        {
            if (!seen[target])
            {
                seen[target] = true;
                pending.Enqueue(item: target);
            }
        }

        while (pending.TryDequeue(result: out var index))
        {
            var terminator = _blocks[index].Terminator;

            if (terminator.Transfer == ComputeTransfer.Return)
            {
                returns = true;

                continue;
            }

            Visit(target: terminator.Target);

            if (terminator.Transfer == ComputeTransfer.Branch)
            {
                Visit(target: terminator.Alternative);
            }
        }

        if (!returns || seen.Contains(value: false))
        {
            throw new ArgumentException(
                message: "Compute graph requires a reachable return and no unreachable blocks.");
        }
    }

    /// <summary>CPU oracle. The supported floating-point validation domain is finite normal values and zeros.</summary>
    public uint[] Evaluate(
        ReadOnlySpan<uint> input)
    {
        if (input.Length != StateWords)
        {
            throw new ArgumentException(
                message: "Invalid packed compute input extent.",
                paramName: nameof(input));
        }

        var values = new ComputeVector[_registers.Length];

        for (var index = 0; index < _inputs.Length; index++)
        {
            var start = index * 4;

            values[_inputs[index]] =
                new ComputeVector(
                    X: input[index: start],
                    Y: input[index: start + 1],
                    Z: input[index: start + 2],
                    W: input[index: start + 3]);
        }

        var current = 0;
        var returned = false;

        for (var step = 0; step < BlockBudget && !returned; step++)
        {
            var block = _blocks[current];

            foreach (var instruction in block.Instructions)
            {
                values[instruction.Destination] = EvaluateInstruction(
                    instruction: instruction,
                    values: values);
            }

            var end = block.Terminator;

            switch (end.Transfer)
            {
                case ComputeTransfer.Return:

                    returned = true;

                    break;

                case ComputeTransfer.Jump:

                    current = end.Target;

                    break;

                case ComputeTransfer.Branch:

                    current = values[end.Condition].X != 0
                        ? end.Target
                        : end.Alternative;

                    break;
            }
        }

        var result = new uint[StateWords];

        // A non-returning program must not publish partial outputs.
        if (returned)
        {
            for (var index = 0; index < _outputs.Length; index++)
            {
                var value = values[_outputs[index]];
                var start = index * 4;

                result[start] = value.X;
                result[start + 1] = value.Y;
                result[start + 2] = value.Z;
                result[start + 3] = value.W;
            }

            result[StatusWord] = 1;
        }

        return result;
    }

    private ComputeVector EvaluateInstruction(
        ComputeInstruction instruction,
        ComputeVector[] values)
    {
        if (instruction.Operation == ComputeOperation.Constant)
        {
            return instruction.Literal;
        }

        var left = values[instruction.Left];

        if (instruction.Operation is ComputeOperation.Copy or ComputeOperation.Bitcast)
        {
            return left;
        }

        if (instruction.Operation == ComputeOperation.Swizzle)
        {
            var lanes = instruction.Literal;

            return new ComputeVector(
                X: left.Lane(index: (int)lanes.X),
                Y: left.Lane(index: (int)lanes.Y),
                Z: left.Lane(index: (int)lanes.Z),
                W: left.Lane(index: (int)lanes.W));
        }

        var right = values[instruction.Right];

        var mask = instruction.Operation == ComputeOperation.Select
            ? values[instruction.Mask]
            : default(ComputeVector);

        var kind = Kind(register: instruction.Left);

        return new ComputeVector(
            X: EvaluateLane(
                operation: instruction.Operation,
                kind: kind,
                left: left.X,
                right: right.X,
                mask: mask.X),
            Y: EvaluateLane(
                operation: instruction.Operation,
                kind: kind,
                left: left.Y,
                right: right.Y,
                mask: mask.Y),
            Z: EvaluateLane(
                operation: instruction.Operation,
                kind: kind,
                left: left.Z,
                right: right.Z,
                mask: mask.Z),
            W: EvaluateLane(
                operation: instruction.Operation,
                kind: kind,
                left: left.W,
                right: right.W,
                mask: mask.W));
    }

    private static uint EvaluateLane(
        ComputeOperation operation,
        ComputeValueKind kind,
        uint left,
        uint right,
        uint mask)
    {
        if (operation == ComputeOperation.Select)
        {
            return mask != 0
                ? left
                : right;
        }

        if (kind == ComputeValueKind.Float32)
        {
            var leftFloat = BitConverter.UInt32BitsToSingle(value: left);
            var rightFloat = BitConverter.UInt32BitsToSingle(value: right);

            return operation switch
            {
                ComputeOperation.Add => BitConverter.SingleToUInt32Bits(value: leftFloat + rightFloat),
                ComputeOperation.Subtract => BitConverter.SingleToUInt32Bits(value: leftFloat - rightFloat),
                ComputeOperation.Multiply => BitConverter.SingleToUInt32Bits(value: leftFloat * rightFloat),
                ComputeOperation.LessThan => leftFloat < rightFloat
                    ? 1u
                    : 0u,
                ComputeOperation.Equal => leftFloat == rightFloat
                    ? 1u
                    : 0u,
                var _ => throw new InvalidOperationException(message: "Invalid float operation.")
            };
        }

        return operation switch
        {
            ComputeOperation.Add => unchecked(left + right),
            ComputeOperation.Subtract => unchecked(left - right),
            ComputeOperation.Multiply => unchecked(left * right),
            ComputeOperation.And => left & right,
            ComputeOperation.Or => left | right,
            ComputeOperation.Xor => left ^ right,
            ComputeOperation.LessThan => left < right
                ? 1u
                : 0u,
            ComputeOperation.Equal => left == right
                ? 1u
                : 0u,
            var _ => throw new InvalidOperationException(message: "Invalid unsigned operation.")
        };
    }

    /// <summary>Emit a bounded typed compute kernel for the existing 103-word R32_UINT adapter.</summary>
    public string EmitHlsl()
    {
        var source = new StringBuilder(
            value: "Buffer<uint> Input : register(t0);\n"
            + "RWBuffer<uint> Output : register(u0);\n"
            + "[numthreads(1,1,1)]\n"
            + "void main()\n{\n");

        for (var index = 0; index < _registers.Length; index++)
        {
            source.AppendLine(
                value: _registers[index] == ComputeValueKind.Float32
                    ? $"    precise float4 r{index} = float4(0,0,0,0);"
                    : $"    uint4 r{index} = uint4(0,0,0,0);");
        }

        for (var index = 0; index < _inputs.Length; index++)
        {
            var register = _inputs[index];
            var start = index * 4;

            var expression =
                $"uint4(Input[{start}],Input[{start + 1}]," + $"Input[{start + 2}],Input[{start + 3}])";

            source.AppendLine(
                handler: $"    r{register} = {FromBits(register: register, expression: expression)};");
        }

        source.AppendLine(value: "    uint pc = 0u;");
        source.AppendLine(value: "    bool done = false;");

        source.AppendLine(
            handler: $"    [loop] for (uint stepIndex = 0u; " + $"stepIndex < {BlockBudget}u; ++stepIndex)");

        source.AppendLine(value: "    {");
        source.AppendLine(value: "        uint currentPc = pc;");

        for (var index = 0; index < _blocks.Length; index++)
        {
            var block = _blocks[index];

            source.AppendLine(handler: $"        if (currentPc == {index}u)");
            source.AppendLine(value: "        {");

            foreach (var instruction in block.Instructions)
            {
                source.AppendLine(
                    handler: $"            r{instruction.Destination} = "
                    + $"{EmitInstruction(instruction: instruction)};");
            }

            var end = block.Terminator;

            var transfer = end.Transfer switch
            {
                ComputeTransfer.Return => "done = true;",
                ComputeTransfer.Jump => $"pc = {end.Target}u;",
                ComputeTransfer.Branch =>
                    $"pc = r{end.Condition}.x != 0u " + $"? {end.Target}u : {end.Alternative}u;",
                var _ => throw new InvalidOperationException(
                    message: "Invalid compute transfer.")
            };

            source.AppendLine(handler: $"            {transfer}");
            source.AppendLine(value: "        }");
        }

        source.AppendLine(value: "        if (done)");
        source.AppendLine(value: "        {");
        source.AppendLine(value: "            break;");
        source.AppendLine(value: "        }");
        source.AppendLine(value: "    }");

        // Failed execution must not publish partial results.

        source.AppendLine(value: "    if (!done)");
        source.AppendLine(value: "    {");

        source.AppendLine(
            handler: $"        [unroll] for (uint i = 0u; i < {StatusWord}u; ++i)");

        source.AppendLine(value: "        {");
        source.AppendLine(value: "            Output[i] = 0u;");
        source.AppendLine(value: "        }");

        source.AppendLine(handler: $"        Output[{StatusWord}] = 0u;");
        source.AppendLine(value: "        return;");
        source.AppendLine(value: "    }");

        // Publish successful execution results.

        for (var index = 0; index < _outputs.Length; index++)
        {
            var register = _outputs[index];

            var expression = Kind(register: register) == ComputeValueKind.Float32
                ? $"asuint(r{register})"
                : $"r{register}";

            source.AppendLine(
                handler: $"    uint4 packed{index} = {expression};");

            for (var lane = 0; lane < 4; lane++)
            {
                source.AppendLine(
                    handler: $"    Output[{index * 4 + lane}] = " + $"packed{index}.{LaneNames[index: lane]};");
            }
        }

        source.AppendLine(
            handler: $"    [unroll] for (uint unusedIndex = {_outputs.Length * 4}u; "
            + $"unusedIndex < {StatusWord}u; ++unusedIndex)");

        source.AppendLine(value: "    {");
        source.AppendLine(value: "        Output[unusedIndex] = 0u;");
        source.AppendLine(value: "    }");

        source.AppendLine(handler: $"    Output[{StatusWord}] = 1u;");
        source.AppendLine(value: "}");

        return source.ToString();
    }

    private string FromBits(
        int register,
        string expression)
    {
        return Kind(register: register) == ComputeValueKind.Float32
            ? $"asfloat({expression})"
            : expression;
    }

    private string EmitInstruction(
        ComputeInstruction instruction)
    {
        var left = $"r{instruction.Left}";
        var right = $"r{instruction.Right}";
        var literal = instruction.Literal;

        switch (instruction.Operation)
        {
            case ComputeOperation.Constant:

                return FromBits(
                    register: instruction.Destination,
                    expression: $"uint4(0x{literal.X:X8}u,0x{literal.Y:X8}u,0x{literal.Z:X8}u,0x{literal.W:X8}u)");

            case ComputeOperation.Copy:

                return left;

            case ComputeOperation.Bitcast:

                return Kind(register: instruction.Destination) == ComputeValueKind.Float32
                    ? $"asfloat({left})"
                    : $"asuint({left})";

            case ComputeOperation.Swizzle:

                return
                    $"{left}.{LaneNames[index: (int)literal.X]}{LaneNames[index: (int)literal.Y]}{LaneNames[index: (int)literal.Z]}{LaneNames[index: (int)literal.W]}";

            case ComputeOperation.LessThan:
            case ComputeOperation.Equal:

                var comparison = instruction.Operation == ComputeOperation.LessThan
                    ? "<"
                    : "==";

                return "uint4("
                    + string.Join(
                        separator: ",",
                        values: LaneNames.Select(
                            selector: lane => $"({left}.{lane} {comparison} {right}.{lane}) ? 1u : 0u"))
                    + ")";

            case ComputeOperation.Select:

                var type = Kind(register: instruction.Destination) == ComputeValueKind.Float32
                    ? "float4"
                    : "uint4";

                var mask = $"r{instruction.Mask}";

                return type
                    + "("
                    + string.Join(
                        separator: ",",
                        values: LaneNames.Select(
                            selector: lane => $"{mask}.{lane} != 0u ? {left}.{lane} : {right}.{lane}"))
                    + ")";
        }

        var operation = instruction.Operation switch
        {
            ComputeOperation.Add => "+",
            ComputeOperation.Subtract => "-",
            ComputeOperation.Multiply => "*",
            ComputeOperation.And => "&",
            ComputeOperation.Or => "|",
            ComputeOperation.Xor => "^",
            var _ => throw new InvalidOperationException(message: "Invalid compute operation.")
        };

        return $"{left} {operation} {right}";
    }
}
