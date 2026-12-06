// /*
//  * @file Bc7BlockEncoderCompiler.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Bc7BlockEncoderCompiler.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file Bc7BlockEncoderCompiler.cs
 * @description Lowers the verified BC7 Mode 6 instruction stream to host compute.
 * @author Damon William
 * @date 2026-12-02
 */

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Shaders.Compute;

public sealed class Bc7BlockEncoderCompiler
{
    public const string ContainerHash = "A77572D5C503706A082B3A6BC36B3CECEDF1123C9F3ACD410298174B5A9DA468";

    private const string NativeHash = "D1FA05C757E2032CDC316059F6B30B62DC4D8A58798DD2043B5C43BEF6D6B5E4";

    private const int WaveLanes = 64;

    private const int GroupSize = 8;

    private const int VectorCount = 114;

    private const int ScalarCount = 22;

    private const int MaximumBlockVisits = 512;

    private const uint ByteMask = byte.MaxValue;

    private const uint VectorSelectorMask = 0x1ff;

    private const uint FirstVectorSelector = 256;

    private const uint LiteralSelector = 255;

    private const uint OffsetSelector = 124;

    private const uint CompareMaskSelector = 106;

    private const uint ExecutionMaskSelector = 126;

    private const uint AnchorIndexDestinationWord = 0xd541001a;

    private const uint AnchorIndexOperandWord = 0x03c234ff;

    private const uint FifteenFloatBits = 0x41700000;

    private const uint PackEndpointByte = 0x7e060ef9;

    private const uint ConvertDwordIntoHighByte = 0x00060303;

    private readonly byte[] _code;

    private readonly StringBuilder _source = new();

    private Bc7BlockEncoderCompiler(
        byte[] code)
    {
        _code = code;
    }

    public static bool Matches(
        NativeProgram program)
    {
        return program.VectorRegisters == VectorCount
            && program.ScalarRegisters == ScalarCount
            && Convert.ToHexString(inArray: SHA256.HashData(source: program.Code)) == NativeHash
            && NativeTextureBlockLayout.TryRead(
                program: program,
                layout: out var _);
    }

    public static string Lower(
        NativeProgram program)
    {
        if (!Matches(program: program))
        {
            throw new NotSupportedException(message: "BC7 encoder identity or binding layout mismatch.");
        }

        return new Bc7BlockEncoderCompiler(code: program.Code).EmitProgram();
    }

    private string EmitProgram()
    {
        if (!Rdna2EntryPrelude.TrySkip(
                code: _code,
                offset: out var entryOffset))
        {
            throw new NotSupportedException(message: "BC7 encoder entry prelude mismatch.");
        }

        var instructions = Gfx10ControlFlow
            .Decode(code: _code)
            .Where(predicate: instruction => instruction.Offset >= entryOffset)
            .ToArray();

        var leaders = new HashSet<int> { instructions[0].Offset };

        foreach (var instruction in instructions)
        {
            if (instruction.Flow is Gfx10Flow.Conditional or Gfx10Flow.Jump)
            {
                leaders.Add(item: instruction.Target);
            }

            if (instruction.Flow == Gfx10Flow.Conditional)
            {
                leaders.Add(item: instruction.Next);
            }
        }

        _source.AppendLine(
            handler: $$"""
                       Texture2D<float4> InputTexture : register(t0);
                       RWTexture2D<uint4> OutputBlocks : register(u0);
                       SamplerState BlockSampler : register(s0);
                       cbuffer BlockParameters : register(b0) { uint4 GuestConstants; };
                       groupshared uint laneVotes[{{WaveLanes}}];
                       groupshared uint waveVote;

                       bool AnyLogicalLane(bool vote, uint laneIndex) {
                           laneVotes[laneIndex] = vote ? 1u : 0u;
                           GroupMemoryBarrierWithGroupSync();
                           if (laneIndex == 0u) {
                               uint combinedVote = 0u;
                               [unroll] for (uint voteIndex = 0; voteIndex < {{WaveLanes}}; ++voteIndex) {
                                   combinedVote |= laneVotes[voteIndex];
                               }
                               waveVote = combinedVote;
                           }
                           GroupMemoryBarrierWithGroupSync();
                           bool any = waveVote != 0u;
                           GroupMemoryBarrierWithGroupSync();
                           return any;
                       }

                       float LegacyMultiply(float left, float right) {
                           return left == 0.0f || right == 0.0f ? 0.0f : left * right;
                       }

                       uint ToUnsigned(float value) {
                           uint result = 0u;
                           if (value >= 4294967296.0f) { result = 0xffffffffu; }
                           else if (value > 0.0f) { result = (uint)value; }
                           return result;
                       }

                       uint ToSignedBits(float value) {
                           uint result = 0u;
                           if (value >= 2147483648.0f) { result = 0x7fffffffu; }
                           else if (value <= -2147483648.0f) { result = 0x80000000u; }
                           else if (!isnan(value)) { result = asuint((int)value); }
                           return result;
                       }

                       [numthreads({{GroupSize}}, {{GroupSize}}, 1)]
                       void main(uint3 groupId : SV_GroupID, uint3 localId : SV_GroupThreadID, uint laneIndex : SV_GroupIndex) {
                           uint vectorRegisters[{{VectorCount}}];
                           uint scalarRegisters[{{ScalarCount}}];
                           bool scalarMasks[{{ScalarCount}}];
                           [unroll] for (uint vectorIndex = 0; vectorIndex < {{VectorCount}}; ++vectorIndex) {
                               vectorRegisters[vectorIndex] = 0u;
                           }
                           [unroll] for (uint scalarIndex = 0; scalarIndex < {{ScalarCount}}; ++scalarIndex) {
                               scalarRegisters[scalarIndex] = 0u;
                               scalarMasks[scalarIndex] = false;
                           }
                           vectorRegisters[0] = localId.x;
                           vectorRegisters[1] = localId.y;
                           scalarRegisters[5] = groupId.x;
                           scalarRegisters[6] = groupId.y;
                           uint relativeOffset = 0u;
                           bool laneActive = true;
                           bool vectorCondition = false;
                           bool scalarCondition = false;
                           uint2 outputExtent;
                           uint4 gatheredSamples;
                           OutputBlocks.GetDimensions(outputExtent.x, outputExtent.y);
                           uint programCounter = {{instructions[0].Offset}}u;
                           bool done = false;
                           [loop] for (uint visit = 0; visit < {{MaximumBlockVisits}} && !done; ++visit) {
                       """);

        var uniformConditionAvailable = false;

        for (var index = 0; index < instructions.Length; index++)
        {
            var instruction = instructions[index];

            if (leaders.Contains(item: instruction.Offset))
            {
                uniformConditionAvailable = false;

                _source.AppendLine(
                    handler: $"{(index == 0 ? "if" : "else if")} (programCounter == {instruction.Offset}u) {{");
            }

            uniformConditionAvailable = instruction.Encoding switch
            {
                Gfx10Encoding.Sopc => true,
                Gfx10Encoding.Sopk when instruction.Opcode != 0 => true,
                Gfx10Encoding.Sop2 => false,
                var _ => uniformConditionAvailable
            };

            Emit(
                instruction: instruction,
                uniformConditionAvailable: uniformConditionAvailable);

            if (index + 1 == instructions.Length || leaders.Contains(item: instructions[index + 1].Offset))
            {
                if (instruction.Flow == Gfx10Flow.Next)
                {
                    _source.AppendLine(handler: $"programCounter = {instruction.Next}u;");
                }

                _source.AppendLine(value: "}");
            }
        }

        _source.AppendLine(value: "else { done = true; } } }");

        return _source.ToString();
    }

    private void Emit(
        Gfx10Instruction instruction,
        bool uniformConditionAvailable)
    {
        switch (instruction.Encoding)
        {
            case Gfx10Encoding.Sopp:

                EmitFlow(
                    instruction: instruction,
                    uniformConditionAvailable: uniformConditionAvailable);

                break;

            case Gfx10Encoding.Sop1 or Gfx10Encoding.Sop2 or Gfx10Encoding.Sopc or Gfx10Encoding.Sopk:

                EmitScalar(instruction: instruction);

                break;

            case Gfx10Encoding.Smem:

                EmitDescriptorRead(instruction: instruction);

                break;

            case Gfx10Encoding.Vop1 or Gfx10Encoding.Vop2 or Gfx10Encoding.Vopc:

                EmitVector(instruction: instruction);

                break;

            case Gfx10Encoding.Vop3:

                EmitExtendedVector(instruction: instruction);

                break;

            case Gfx10Encoding.Mimg:

                EmitImage(instruction: instruction);

                break;

            default:

                throw Unsupported(instruction: instruction);
        }
    }

    private void EmitFlow(
        Gfx10Instruction instruction,
        bool uniformConditionAvailable)
    {
        // Prefetch and wait only schedule memory on the guest. Typed host operations carry those dependencies.
        switch (instruction.Opcode)
        {
            case 0 or 0xc or 0x20:

                return;

            case 1:

                _source.AppendLine(value: "done = true;");

                return;

            case 2:

                _source.AppendLine(handler: $"programCounter = {instruction.Target}u;");

                return;
        }

        var predicate = instruction.Opcode switch
        {
            4 when uniformConditionAvailable => "!scalarCondition",
            5 when uniformConditionAvailable => "scalarCondition",
            7 => "AnyLogicalLane(vectorCondition, laneIndex)",
            8 => "!AnyLogicalLane(laneActive, laneIndex)",
            var _ => throw Unsupported(instruction: instruction)
        };

        _source.AppendLine(handler: $"programCounter = {predicate} ? {instruction.Target}u : {instruction.Next}u;");
    }

    private void EmitScalar(
        Gfx10Instruction instruction)
    {
        var word = instruction.Word0;
        var firstSelector = word & ByteMask;
        var secondSelector = (word >> 8) & ByteMask;
        var destination = (word >> 16) & 0x7f;
        var opcode = instruction.Opcode;

        if (instruction.Encoding == Gfx10Encoding.Sop1 && opcode == 4)
        {
            _source.AppendLine(
                handler:
                $"{Mask(selector: destination, instruction: instruction)} = {Mask(selector: firstSelector, instruction: instruction)};");

            return;
        }

        if (instruction.Encoding == Gfx10Encoding.Sop2 && opcode is 0xf or 0x15)
        {
            var result = Mask(
                selector: destination,
                instruction: instruction);

            var right = Mask(
                selector: secondSelector,
                instruction: instruction);

            var rightCondition = opcode == 0xf
                ? right
                : $"!{right}";

            _source.AppendLine(
                handler: $"{result} = {Mask(selector: firstSelector, instruction: instruction)} && {rightCondition};");

            return;
        }

        switch (instruction.Encoding)
        {
            case Gfx10Encoding.Sopc when opcode == 6:

                _source.AppendLine(
                    handler:
                    $"scalarCondition = {Operand(selector: firstSelector, instruction: instruction)} == {Operand(selector: secondSelector, instruction: instruction)};");

                return;

            case Gfx10Encoding.Sopk when opcode is 0 or 0xb or 0xd:

            {
                var register = Scalar(
                    selector: destination,
                    instruction: instruction);

                var immediate = unchecked((ushort)word);

                if (opcode == 0)
                {
                    _source.AppendLine(handler: $"{register} = 0x{unchecked((uint)(short)immediate):X8}u;");
                }
                else
                {
                    _source.AppendLine(
                        handler: $"scalarCondition = {register} {(opcode == 0xb ? ">" : "<")} {immediate}u;");
                }

                return;
            }

            case Gfx10Encoding.Sop1 when opcode is 3 or 0xb:

            {
                var operand = Operand(
                    selector: firstSelector,
                    instruction: instruction);

                var expression = opcode == 3
                    ? operand
                    : $"reversebits({operand})";

                _source.AppendLine(
                    handler: $"{Scalar(selector: destination, instruction: instruction)} = {expression};");

                return;
            }

            case Gfx10Encoding.Sop2 when opcode is 2 or 3 or 0xe:

            {
                var operatorToken = opcode switch { 2 => "+", 3 => "-", var _ => "&" };

                _source.AppendLine(
                    handler: $"{Scalar(selector: destination, instruction: instruction)} = "
                    + $"{Operand(selector: firstSelector, instruction: instruction)} {operatorToken} {Operand(selector: secondSelector, instruction: instruction)};");

                return;
            }

            default:

                throw Unsupported(instruction: instruction);
        }
    }

    private void EmitVector(
        Gfx10Instruction instruction)
    {
        var word = instruction.Word0;
        var firstSelector = word & VectorSelectorMask;
        var opcode = instruction.Opcode;

        if (instruction.Encoding == Gfx10Encoding.Vopc)
        {
            var left = Operand(
                selector: firstSelector,
                instruction: instruction);

            var right = Vector(
                selector: (word >> 9) & ByteMask,
                instruction: instruction);

            var unsigned = opcode == 0xc1;

            var leftValue = unsigned
                ? left
                : $"asfloat({left})";

            var rightValue = unsigned
                ? right
                : $"asfloat({right})";

            var relation = opcode switch { 0xc1 => 1, >= 0x10 and <= 0x1f => opcode - 0x10, var _ => opcode };

            var comparison = Compare(
                left: leftValue,
                right: rightValue,
                relation: relation,
                instruction: instruction);

            var destination = opcode is >= 0x10 and <= 0x1f
                ? "laneActive"
                : "vectorCondition";

            _source.AppendLine(handler: $"{destination} = laneActive && ({comparison});");

            return;
        }

        var destinationIndex = (word >> 17) & ByteMask;

        var target = Vector(
            selector: destinationIndex,
            instruction: instruction);

        if (word == PackEndpointByte && instruction.Word1 == ConvertDwordIntoHighByte)
        {
            var unpacked = Vector(
                selector: instruction.Word1 & ByteMask,
                instruction: instruction);

            _source.AppendLine(
                handler: $"if (laneActive) {{ {target} = (ToUnsigned(asfloat({unpacked})) & 255u) << 24u; }}");

            return;
        }

        var first = Operand(
            selector: firstSelector,
            instruction: instruction);

        string expression;

        if (instruction.Encoding == Gfx10Encoding.Vop1)
        {
            if (opcode == 0)
            {
                return;
            }

            if (opcode == 0x42)
            {
                target = $"vectorRegisters[{destinationIndex}u + relativeOffset]";
            }

            expression = opcode switch
            {
                1 or 0x42 => first,
                5 => $"asuint((float)asint({first}))",
                6 => $"asuint((float){first})",
                7 => $"ToUnsigned(asfloat({first}))",
                8 => $"ToSignedBits(asfloat({first}))",
                0x25 => $"asuint(exp2(asfloat({first})))",
                0x27 => $"asuint(log2(asfloat({first})))",
                0x2a => $"asuint(rcp(asfloat({first})))",
                0x2e => $"asuint(rsqrt(asfloat({first})))",
                0x43 when firstSelector >= FirstVectorSelector =>
                    $"vectorRegisters[{firstSelector - FirstVectorSelector}u + relativeOffset]",
                var _ => throw Unsupported(instruction: instruction)
            };
        }
        else
        {
            var right = Vector(
                selector: (word >> 9) & ByteMask,
                instruction: instruction);

            expression = opcode switch
            {
                1 => $"vectorCondition ? {right} : {first}",
                3 => $"asuint(asfloat({first}) + asfloat({right}))",
                4 => $"asuint(asfloat({first}) - asfloat({right}))",
                7 => $"asuint(LegacyMultiply(asfloat({first}), asfloat({right})))",
                0x16 => $"{right} >> ({first} & 31u)",
                0x1a => $"{right} << ({first} & 31u)",
                0x1c => $"{first} | {right}",
                0x26 => $"{first} - {right}",
                0x2b => $"asuint(mad(asfloat({first}), asfloat({right}), asfloat({target})))",
                var _ => throw Unsupported(instruction: instruction)
            };
        }

        _source.AppendLine(handler: $"if (laneActive) {{ {target} = {expression}; }}");
    }

    private void EmitExtendedVector(
        Gfx10Instruction instruction)
    {
        var word = instruction.Word1;
        var destination = instruction.Word0 & ByteMask;
        var first = word & VectorSelectorMask;
        var second = (word >> 9) & VectorSelectorMask;
        var third = (word >> 18) & VectorSelectorMask;
        var opcode = instruction.Opcode;

        var leftBits = Operand(
            selector: first,
            instruction: instruction);

        var rightBits = Operand(
            selector: second,
            instruction: instruction);

        var left = ModifiedFloat(
            bits: leftBits,
            instruction: instruction,
            index: 0);

        var right = ModifiedFloat(
            bits: rightBits,
            instruction: instruction,
            index: 1);

        if (opcode == 2)
        {
            _source.AppendLine(
                handler:
                $"{Mask(selector: destination, instruction: instruction)} = laneActive && ({left} == {right});");

            return;
        }

        var target = Vector(
            selector: destination,
            instruction: instruction);

        var expression = opcode switch
        {
            0x101 => $"{Mask(selector: third, instruction: instruction)} ? {rightBits} : {leftBits}",
            0x346 => $"({leftBits} << ({rightBits} & 31u)) + {Operand(selector: third, instruction: instruction)}",
            0x36f => $"({leftBits} << ({rightBits} & 31u)) | {Operand(selector: third, instruction: instruction)}",
            0x372 => $"{leftBits} | {rightBits} | {Operand(selector: third, instruction: instruction)}",
            var _ => null
        };

        if (expression == null)
        {
            expression = opcode switch
            {
                0x103 => $"{left} + {right}",
                0x107 => $"LegacyMultiply({left}, {right})",
                0x110 => $"max({left}, {right})",
                0x12b => $"mad({left}, {right}, asfloat({target}))",

                // A clamped projection becomes the anchor's four-bit index before the endpoint swap.
                0x141 when instruction.Word0 == AnchorIndexDestinationWord
                    && word == AnchorIndexOperandWord
                    && Literal(instruction: instruction) == FifteenFloatBits =>
                    $"mad({left}, {right}, 0.5f)",
                0x14b =>
                    $"mad({left}, {right}, {ModifiedFloat(bits: Operand(selector: third, instruction: instruction), instruction: instruction, index: 2)})",
                0x151 =>
                    $"min(min({left}, {right}), {ModifiedFloat(bits: Operand(selector: third, instruction: instruction), instruction: instruction, index: 2)})",
                0x154 =>
                    $"max(max({left}, {right}), {ModifiedFloat(bits: Operand(selector: third, instruction: instruction), instruction: instruction, index: 2)})",
                var _ => throw Unsupported(instruction: instruction)
            };

            if ((instruction.Word0 & 0x8000) != 0)
            {
                expression = $"saturate({expression})";
            }

            expression = $"asuint({expression})";
        }

        _source.AppendLine(handler: $"if (laneActive) {{ {target} = {expression}; }}");
    }

    private void EmitDescriptorRead(
        Gfx10Instruction instruction)
    {
        // The admitted root layout supplies SRV, UAV and CBV views. Only the two CBV fields enter the ALU.
        switch (instruction.Word0, instruction.Word1)
        {
            case (0xf4080402, 0xfa000040): // CBV descriptor
            case (0xf40c0202, 0xfa000000): // SRV descriptor
            case (0xf40c0002, 0xfa000020): // UAV descriptor

                return;

            case (0xf4200008, 0xfa000000):

                _source.AppendLine(value: "scalarRegisters[0] = GuestConstants.x;");

                return;

            case (0xf4200408, 0xfa000008):

                _source.AppendLine(value: "scalarRegisters[16] = GuestConstants.z;");

                return;

            default:

                throw Unsupported(instruction: instruction);
        }
    }

    private void EmitImage(
        Gfx10Instruction instruction)
    {
        var address = instruction.Word1 & ByteMask;
        var startRegister = (instruction.Word1 >> 8) & ByteMask;

        if (instruction.Opcode == 8 && instruction.Word1 == 0x1000)
        {
            _source.AppendLine(
                handler: $"uint2 block = uint2(vectorRegisters[{address}], vectorRegisters[{address + 1}]);");

            _source.AppendLine(value: "if (laneActive && all(block < outputExtent)) {");

            _source.AppendLine(
                handler:
                $"OutputBlocks[block] = uint4(vectorRegisters[{startRegister}], vectorRegisters[{startRegister + 1}], "
                + $"vectorRegisters[{startRegister + 2}], vectorRegisters[{startRegister + 3}]); }}");

            return;
        }

        var component = ((instruction.Word0 >> 8) & 15U) switch
        {
            1 => "Red", 2 => "Green", 4 => "Blue", 8 => "Alpha", var _ => throw Unsupported(instruction: instruction)
        };

        var addressTail = BinaryPrimitives.ReadUInt32LittleEndian(source: _code.AsSpan(start: instruction.Offset + 8));

        var firstCoordinate = instruction.Opcode switch
        {
            0x47 => address,
            0x57 => addressTail & ByteMask,
            var _ => throw Unsupported(instruction: instruction)
        };

        var secondCoordinate = instruction.Opcode == 0x47
            ? addressTail
            : addressTail >> 8;

        var offset = instruction.Opcode == 0x47
            ? (0, 0)
            : address switch
            {
                8 => (0, 2), 9 => (2, 0), 21 => (2, 2), var _ => throw Unsupported(instruction: instruction)
            };

        _source.AppendLine(
            handler: $"gatheredSamples = asuint(InputTexture.Gather{component}(BlockSampler, "
            + $"float2(asfloat({Vector(selector: firstCoordinate, instruction: instruction)}), asfloat({Vector(selector: secondCoordinate, instruction: instruction)})), "
            + $"int2({offset.Item1}, {offset.Item2})));");

        for (var index = 0U; index < 4; index++)
        {
            _source.AppendLine(
                handler:
                $"{Vector(selector: startRegister + index, instruction: instruction)} = gatheredSamples[{index}];");
        }
    }

    private static string Compare(
        string left,
        string right,
        int relation,
        Gfx10Instruction instruction)
    {
        return relation switch
        {
            1 => $"{left} < {right}",
            3 => $"{left} <= {right}",
            5 => $"{left} < {right} || {left} > {right}",
            6 => $"{left} >= {right}",
            var _ => throw Unsupported(instruction: instruction)
        };
    }

    private static string ModifiedFloat(
        string bits,
        Gfx10Instruction instruction,
        int index)
    {
        var absolute = (instruction.Word0 & (1u << (8 + index))) != 0;
        var negate = (instruction.Word1 & (1u << (29 + index))) != 0;

        var value = absolute
            ? $"abs(asfloat({bits}))"
            : $"asfloat({bits})";

        return negate
            ? $"-{value}"
            : value;
    }

    private string Operand(
        uint selector,
        Gfx10Instruction instruction)
    {
        return selector switch
        {
            < ScalarCount or OffsetSelector => Scalar(
                selector: selector,
                instruction: instruction),
            >= 128 and <= 192 => $"{selector - 128}u",
            >= 193 and <= 208 => $"0x{unchecked(192U - selector):X8}u",
            240 => "0x3F000000u", 241 => "0xBF000000u",
            242 => "0x3F800000u", 243 => "0xBF800000u",
            244 => "0x40000000u", 245 => "0xC0000000u",
            246 => "0x40800000u", 247 => "0xC0800000u",
            LiteralSelector => $"0x{Literal(instruction: instruction):X8}u",
            >= FirstVectorSelector => Vector(
                selector: selector - FirstVectorSelector,
                instruction: instruction),
            var _ => throw Unsupported(instruction: instruction)
        };
    }

    private uint Literal(
        Gfx10Instruction instruction)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(source: _code.AsSpan(start: instruction.Next - sizeof(uint)));
    }

    private static string Vector(
        uint selector,
        Gfx10Instruction instruction)
    {
        return selector < VectorCount
            ? $"vectorRegisters[{selector}]"
            : throw Unsupported(instruction: instruction);
    }

    private static string Scalar(
        uint selector,
        Gfx10Instruction instruction)
    {
        return selector switch
        {
            < ScalarCount => $"scalarRegisters[{selector}]",
            OffsetSelector => "relativeOffset",
            var _ => throw Unsupported(instruction: instruction)
        };
    }

    private static string Mask(
        uint selector,
        Gfx10Instruction instruction)
    {
        return selector switch
        {
            < ScalarCount when (selector & 1u) == 0 => $"scalarMasks[{selector}]",
            CompareMaskSelector => "vectorCondition",
            ExecutionMaskSelector => "laneActive",
            var _ => throw Unsupported(instruction: instruction)
        };
    }

    private static NotSupportedException Unsupported(
        Gfx10Instruction instruction)
    {
        return new NotSupportedException(
            message: $"BC7 encoder cannot lower {instruction.Encoding} "
            + $"0x{instruction.Opcode:X} at byte 0x{instruction.Offset:X}.");
    }
}
