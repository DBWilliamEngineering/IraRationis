// /*
//  * @file NativeBlockProgramCompiler.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\NativeBlockProgramCompiler.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Shaders.Compute;

public sealed class NativeBlockProgramCompiler
{
    public const string AlphaBc1Container = "119220C1A73F38E82ACD226A8583975F15E4EBED290F6C84D77E01DBF908FE20";

    public const string OpaqueBc1Container = "195D8138F3C51316FA2A6B904BDBC9A9A8665BCDCA8265EF20087C024C902BDA";

    public const string TwoChannelContainer = "B31F4AC2B7F051F6747FBF70A3182AED95EDF7530C522A50928519919E533FE1";

    private const string AlphaNative = "CE7B549B44D27A744A6AB9ABA0DCA4D177BC73886ACF1463D71F4186749A8F5A";

    private const string OpaqueNative = "38ACC7A36B6766F87BCF3A8E820FD192816E06C8E5C6EA838383386170F2E466";

    private const string TwoChannelNative = "B5F05A0FECA0ED3B4D71C9E345422F97FDED6DBFDF287C9329450478F4DACAF9";

    private const int MaximumInstructions = 4096;

    private const int MaximumBlockVisits = 128;

    private const uint SelectorMask = 511;

    private const uint FirstVector = 256;

    private const uint LiteralSelector = 255;

    private const uint Vcc = 106;

    private const uint Exec = 126;

    private const uint M0 = 124;

    private const uint Null = 125;

    private const uint DefaultTableBase = 4;

    private const uint ConstantOffsetX = 0;

    private const uint ConstantOffsetZ = 8;

    private const uint PackedOffsetX = 2;

    private const uint PackedOffsetY = 0x200;

    private const uint PackedOffsetXy = PackedOffsetX | PackedOffsetY;

    private readonly byte[] _code;

    private readonly NativeTextureBlockLayout _layout;

    private readonly Dictionary<uint, uint> _literalVectors = new();

    private readonly bool _narrow;

    private readonly uint _scalars;

    private readonly StringBuilder _source = new();

    private readonly uint _vectors;

    private uint? _constantDescriptorBase;

    private uint? _inputDescriptorBase;

    private uint? _outputDescriptorBase;

    private NativeBlockProgramCompiler(
        byte[] code,
        uint vectors,
        uint scalars,
        bool narrow,
        NativeTextureBlockLayout layout)
    {
        _code = code;
        _vectors = vectors;
        _scalars = scalars;
        _narrow = narrow;
        _layout = layout;
    }

    public static bool IsSupportedContainer(
        string hash)
    {
        return hash is AlphaBc1Container or OpaqueBc1Container or TwoChannelContainer;
    }

    public static bool IsNarrow(
        string hash)
    {
        return hash is AlphaBc1Container or OpaqueBc1Container;
    }

    public static bool TryMatch(
        string containerHash,
        NativeProgram program,
        out NativeTextureBlockLayout layout)
    {
        layout = default(NativeTextureBlockLayout);

        (var nativeHash, var vectors, var scalars) = containerHash switch
        {
            AlphaBc1Container => (AlphaNative, 136U, 24U),
            OpaqueBc1Container => (OpaqueNative, 77U, 22U),
            TwoChannelContainer => (TwoChannelNative, 46U, 18U),
            var _ => (string.Empty, 0U, 0U)
        };

        if (nativeHash.Length == 0
            || program.VectorRegisters != vectors
            || program.ScalarRegisters != scalars
            || Convert.ToHexString(inArray: SHA256.HashData(source: program.Code)) != nativeHash
            || !NativeTextureBlockLayout.TryReadCandidate(
                program: program,
                layout: out var candidate,
                outputRegister: out var outputRegister)
            || candidate.InputOffset != 0
            || candidate.ConstantsOffset != 96
            || (IsNarrow(hash: containerHash)
                ? outputRegister != 6 || candidate.OutputOffset != 64
                : outputRegister != 7 || candidate.OutputOffset != 32))
        {
            return false;
        }

        layout = candidate;

        return true;
    }

    public static string Lower(
        string containerHash,
        NativeProgram program)
    {
        if (!TryMatch(
                containerHash: containerHash,
                program: program,
                layout: out var layout)
            || !Rdna2EntryPrelude.TrySkip(
                code: program.Code,
                offset: out var entry))
        {
            throw new NotSupportedException(
                message: "Native block encoder identity, metadata or entry prelude mismatch.");
        }

        return new NativeBlockProgramCompiler(
            code: program
                .Code.AsSpan(start: entry)
                .ToArray(),
            vectors: program.VectorRegisters,
            scalars: program.ScalarRegisters,
            narrow: IsNarrow(hash: containerHash),
            layout: layout).EmitProgram();
    }

    private string EmitProgram()
    {
        var instructions = Gfx10ControlFlow.Decode(code: _code);

        if (instructions.Length is 0 or > MaximumInstructions
            || !instructions.Any(predicate: static instruction => instruction.Flow == Gfx10Flow.End))
        {
            throw new NotSupportedException(message: "Native block instruction budget or endpgm contract.");
        }

        var leaders = new HashSet<int> { instructions[0].Offset };

        foreach (var instruction in instructions)
        {
            if (instruction.Flow is Gfx10Flow.Jump or Gfx10Flow.Conditional)
            {
                leaders.Add(item: instruction.Target);
            }

            if (instruction.Flow == Gfx10Flow.Conditional)
            {
                leaders.Add(item: instruction.Next);
            }
        }

        for (var index = 1; index < instructions.Length; index++)
        {
            var prior = instructions[index - 1];

            if (prior.Flow != Gfx10Flow.Next || prior.Next != instructions[index].Offset)
            {
                leaders.Add(item: instructions[index].Offset);
            }
        }

        _source.AppendLine(
            handler: $$"""
                       Texture2D<float4> InputTexture : register(t0);
                       RWTexture2D<{{(_narrow ? "uint2" : "uint4")}}> OutputBlocks : register(u0);
                       SamplerState BlockSampler : register(s0);
                       cbuffer BlockParameters : register(b0) { uint4 GuestConstants; };
                       groupshared uint LaneVotes[64];
                       groupshared uint WaveVote;
                       bool AnyLane(bool vote, uint lane) {
                           LaneVotes[lane] = vote ? 1u : 0u;
                           GroupMemoryBarrierWithGroupSync();
                           if (lane == 0u) {
                               uint combined = 0u;
                               [unroll] for (uint i = 0; i < 64; ++i) { combined |= LaneVotes[i]; }
                               WaveVote = combined;
                           }
                           GroupMemoryBarrierWithGroupSync();
                           bool result = WaveVote != 0u;
                           GroupMemoryBarrierWithGroupSync();
                           return result;
                       }
                       float LegacyMul(float a, float b) { return a == 0.0f || b == 0.0f ? 0.0f : a * b; }
                       uint ToUint(float f) {
                           if (isnan(f) || f <= 0.0f) { return 0u; }
                           if (f >= 4294967296.0f) { return 0xffffffffu; }
                           return (uint)f;
                       }
                       uint ToIntBits(float f) {
                           if (isnan(f)) { return 0u; }
                           if (f >= 2147483648.0f) { return 0x7fffffffu; }
                           if (f <= -2147483648.0f) { return 0x80000000u; }
                           return asuint((int)f);
                       }
                       uint ExtractBits(uint x, uint offset, uint width) {
                           return (x >> (offset & 31u)) & ((1u << (width & 31u)) - 1u);
                       }
                       [numthreads(8,8,1)]
                       void main(uint3 groupId : SV_GroupID, uint3 localId : SV_GroupThreadID, uint lane : SV_GroupIndex) {
                           uint v[{{_vectors}}]; uint s[{{_scalars}}]; bool masks[{{_scalars}}];
                           [unroll] for (uint i = 0; i < {{_vectors}}; ++i) { v[i] = 0u; }
                           [unroll] for (uint j = 0; j < {{_scalars}}; ++j) { s[j] = 0u; masks[j] = false; }
                           v[0] = localId.x; v[1] = localId.y;
                           s[5] = groupId.x; s[6] = groupId.y;
                           uint relativeOffset = 0u;
                           bool active = true, vcc = false, scc = false, sccMask = false, sccIsMask = false;
                           uint2 extent; OutputBlocks.GetDimensions(extent.x, extent.y);
                           uint pc = 0u; bool done = false;
                           [loop] for (uint visit = 0; visit < {{MaximumBlockVisits}} && !done; ++visit) {
                       """);

        for (var index = 0; index < instructions.Length; index++)
        {
            var instruction = instructions[index];

            if (leaders.Contains(item: instruction.Offset))
            {
                // Constants used as gather offsets must have a dominating definition in this block.
                _literalVectors.Clear();
                _source.AppendLine(handler: $"{(index == 0 ? "if" : "else if")} (pc == {instruction.Offset}u) {{");
            }

            Emit(instruction: instruction);

            if (index + 1 == instructions.Length || leaders.Contains(item: instructions[index + 1].Offset))
            {
                if (instruction.Flow == Gfx10Flow.Next)
                {
                    _source.AppendLine(handler: $"pc = {instruction.Next}u;");
                }

                _source.AppendLine(value: "}");
            }
        }

        _source.AppendLine(value: "else { done = true; } } }");

        return _source.ToString();
    }

    private void Emit(
        Gfx10Instruction instruction)
    {
        switch (instruction.Encoding)
        {
            case Gfx10Encoding.Sopp:

                EmitFlow(instruction: instruction);

                break;

            case Gfx10Encoding.Sop1 or Gfx10Encoding.Sop2 or Gfx10Encoding.Sopc or Gfx10Encoding.Sopk:

                EmitScalar(instruction: instruction);

                break;

            case Gfx10Encoding.Smem:

                EmitMemory(instruction: instruction);

                break;

            case Gfx10Encoding.Vop1 or Gfx10Encoding.Vop2 or Gfx10Encoding.Vopc:

                EmitVector(instruction: instruction);

                break;

            case Gfx10Encoding.Vop3:

                EmitExtended(instruction: instruction);

                break;

            case Gfx10Encoding.Mimg:

                EmitImage(instruction: instruction);

                break;

            default:

                throw Unsupported(instruction: instruction);
        }
    }

    private void EmitFlow(
        Gfx10Instruction instruction)
    {
        switch (instruction.Opcode)
        {
            case 0 or 0xc or 0x20:

                // Host typed image/CBV operations have synchronous instruction dependencies.
                return;

            case 1:

                _source.AppendLine(value: "done = true;");

                return;

            case 2:

                _source.AppendLine(handler: $"pc = {instruction.Target}u;");

                return;
        }

        var condition = instruction.Opcode switch
        {
            4 => "!(sccIsMask ? AnyLane(sccMask, lane) : scc)",
            7 => "AnyLane(vcc, lane)",
            8 => "!AnyLane(active, lane)",
            var _ => throw Unsupported(instruction: instruction)
        };

        _source.AppendLine(handler: $"pc = {condition} ? {instruction.Target}u : {instruction.Next}u;");
    }

    private void EmitScalar(
        Gfx10Instruction instruction)
    {
        var word = instruction.Word0;
        var first = word & 255U;
        var second = (word >> 8) & 255U;
        var destination = (word >> 16) & 127U;
        var opcode = instruction.Opcode;

        switch (instruction.Encoding)
        {
            case Gfx10Encoding.Sop1 when opcode == 4:

                _source.AppendLine(
                    handler:
                    $"{Mask(register: destination, instruction: instruction)} = {Mask(register: first, instruction: instruction)};");

                return;

            case Gfx10Encoding.Sop1 when opcode == 0x24:

                _source.AppendLine(
                    handler:
                    $"{{ bool previous = active; active = previous && {Mask(register: first, instruction: instruction)}; "
                    + $"{Mask(register: destination, instruction: instruction)} = previous; sccMask = active; sccIsMask = true; }}");

                return;

            case Gfx10Encoding.Sop1 when opcode is 3 or 0xb:

                if (destination != Null)
                {
                    var operand = Operand(
                        selector: first,
                        instruction: instruction);

                    var value = opcode == 3
                        ? operand
                        : $"reversebits({operand})";

                    _source.AppendLine(
                        handler: $"{Scalar(register: destination, instruction: instruction)} = {value};");
                }

                return;

            case Gfx10Encoding.Sopk when opcode == 0:

                _source.AppendLine(
                    handler:
                    $"{Scalar(register: destination, instruction: instruction)} = 0x{unchecked((uint)(short)word):X8}u;");

                return;

            case Gfx10Encoding.Sopc when opcode == 6:

                _source.AppendLine(
                    handler:
                    $"scc = {Operand(selector: first, instruction: instruction)} == {Operand(selector: second, instruction: instruction)}; sccIsMask = false;");

                return;

            case Gfx10Encoding.Sop2 when opcode == 2:

                _source.AppendLine(
                    value:
                    $"{{ uint a = {Operand(selector: first, instruction: instruction)}, b = {Operand(selector: second, instruction: instruction)}; "
                    + $"uint sum = a + b; {Scalar(register: destination, instruction: instruction)} = sum; "
                    + "scc = ((~(a ^ b) & (a ^ sum)) & 0x80000000u) != 0u; sccIsMask = false; }");

                return;

            case Gfx10Encoding.Sop2 when opcode is 0xf or 0x11 or 0x13 or 0x15:

                var left = Mask(
                    register: first,
                    instruction: instruction);

                var right = Mask(
                    register: second,
                    instruction: instruction);

                var expression = opcode switch
                {
                    0xf => $"{left} && {right}", 0x11 => $"{left} || {right}",
                    0x13 => $"{left} != {right}", var _ => $"{left} && !{right}"
                };

                _source.AppendLine(
                    value:
                    $"{{ bool result = {expression}; {Mask(register: destination, instruction: instruction)} = result; "
                    + "sccMask = result; sccIsMask = true; }");

                return;

            default:

                throw Unsupported(instruction: instruction);
        }
    }

    private void EmitMemory(
        Gfx10Instruction instruction)
    {
        var word = instruction.Word0;
        var offset = instruction.Word1 & 0x1fffffU;
        var destination = (word >> 6) & 127U;
        var descriptor = (word & 63U) * 2U;

        if ((instruction.Word1 & 0xffe00000U) != 0xfa000000U || destination >= _scalars)
        {
            throw Unsupported(instruction: instruction);
        }

        if (instruction.Opcode == 2
            && descriptor == DefaultTableBase
            && offset == _layout.ConstantsOffset
            && destination + 4 <= _scalars)
        {
            _constantDescriptorBase = destination;

            return;
        }

        if (instruction.Opcode == 3 && descriptor == DefaultTableBase && destination + 8 <= _scalars)
        {
            if (offset == _layout.InputOffset)
            {
                _inputDescriptorBase = destination;

                return;
            }

            if (offset == _layout.OutputOffset)
            {
                _outputDescriptorBase = destination;

                return;
            }
        }

        if (instruction.Opcode == 8
            && descriptor == _constantDescriptorBase
            && offset is ConstantOffsetX or ConstantOffsetZ)
        {
            _source.AppendLine(
                handler:
                $"{Scalar(register: destination, instruction: instruction)} = GuestConstants.{(offset == ConstantOffsetX ? "x" : "z")};");

            return;
        }

        throw Unsupported(instruction: instruction);
    }

    private void EmitVector(
        Gfx10Instruction instruction)
    {
        var word = instruction.Word0;
        var selector = word & SelectorMask;
        var opcode = instruction.Opcode;

        if (instruction.Encoding == Gfx10Encoding.Vopc)
        {
            var left = Operand(
                selector: selector,
                instruction: instruction);

            var right = Vector(
                register: (word >> 9) & 255U,
                instruction: instruction);

            var cmpx = opcode is >= 0x10 and <= 0x1f or >= 0xd0 and <= 0xdf;

            var relation = cmpx
                ? opcode - 0x10
                : opcode;

            var target = cmpx
                ? "active"
                : "vcc";

            _source.AppendLine(
                handler:
                $"{target} = active && ({Compare(a: left, b: right, opcode: relation, instruction: instruction)});");

            return;
        }

        if (instruction.Encoding == Gfx10Encoding.Vop1 && opcode == 0)
        {
            return;
        }

        var destination = (word >> 17) & 255U;

        var targetRegister = Vector(
            register: destination,
            instruction: instruction);

        var first = Operand(
            selector: selector,
            instruction: instruction);

        _literalVectors.Remove(key: destination);
        string expression;

        if (instruction.Encoding == Gfx10Encoding.Vop1)
        {
            if (opcode == 0x65 && selector >= FirstVector)
            {
                _literalVectors.Remove(key: selector - FirstVector);

                _source.AppendLine(
                    handler:
                    $"if (active) {{ uint temporary = {targetRegister}; {targetRegister} = {first}; {first} = temporary; }}");

                return;
            }

            if (opcode == 1
                && TryConstant(
                    selector: selector,
                    instruction: instruction,
                    value: out var constant))
            {
                _literalVectors[key: destination] = constant;
            }

            expression = opcode switch
            {
                1 => first,
                6 => $"asuint((float){first})",
                7 => $"ToUint(asfloat({first}))",
                8 => $"ToIntBits(asfloat({first}))",
                0x23 => $"asuint(round(asfloat({first})))",
                0x25 => $"asuint(exp2(asfloat({first})))",
                0x27 => $"asuint(log2(asfloat({first})))",
                0x2a => $"asuint(rcp(asfloat({first})))",
                0x2e => $"asuint(rsqrt(asfloat({first})))",
                0x33 => $"asuint(sqrt(asfloat({first})))",
                0x43 when selector >= FirstVector => $"v[{selector - FirstVector}u + relativeOffset]",
                var _ => throw Unsupported(instruction: instruction)
            };
        }
        else
        {
            var right = Vector(
                register: (word >> 9) & 255U,
                instruction: instruction);

            if (opcode == 0x28)
            {
                _source.AppendLine(
                    handler: $"if (active) {{ uint a = {first}, b = {right}, carry = vcc ? 1u : 0u; "
                    + $"uint sum = a + b; uint result = sum + carry; vcc = sum < a || result < sum; {targetRegister} = result; }}");

                return;
            }

            expression = opcode switch
            {
                1 => $"vcc ? {right} : {first}",
                3 => $"asuint(asfloat({first}) + asfloat({right}))",
                4 => $"asuint(asfloat({first}) - asfloat({right}))",
                7 => $"asuint(LegacyMul(asfloat({first}), asfloat({right})))",
                0xf => $"asuint(min(asfloat({first}), asfloat({right})))",
                0x10 => $"asuint(max(asfloat({first}), asfloat({right})))",
                0x13 => $"min({first}, {right})", 0x14 => $"max({first}, {right})",
                0x16 => $"{right} >> ({first} & 31u)", 0x1a => $"{right} << ({first} & 31u)",
                0x1b => $"{first} & {right}", 0x1d => $"{first} ^ {right}",
                0x25 => $"{first} + {right}", 0x26 => $"{first} - {right}",
                0x2b => $"asuint(mad(asfloat({first}), asfloat({right}), asfloat({targetRegister})))",
                var _ => throw Unsupported(instruction: instruction)
            };
        }

        _source.AppendLine(handler: $"if (active) {{ {targetRegister} = {expression}; }}");
    }

    private void EmitExtended(
        Gfx10Instruction instruction)
    {
        var word = instruction.Word1;
        var destination = instruction.Word0 & 255U;
        var first = word & SelectorMask;
        var second = (word >> 9) & SelectorMask;
        var third = (word >> 18) & SelectorMask;
        var opcode = instruction.Opcode;

        var a = Operand(
            selector: first,
            instruction: instruction);

        var b = Operand(
            selector: second,
            instruction: instruction);

        if (opcode is 4 or 5 or 0xc2 or 0xc4)
        {
            _source.AppendLine(
                handler:
                $"{Mask(register: destination, instruction: instruction)} = active && ({Compare(a: a, b: b, opcode: opcode, instruction: instruction)});");

            return;
        }

        var target = Vector(
            register: destination,
            instruction: instruction);

        _literalVectors.Remove(key: destination);

        if (opcode == 0x101)
        {
            _source.AppendLine(
                handler:
                $"if (active) {{ {target} = {Mask(register: third, instruction: instruction)} ? {b} : {a}; }}");

            return;
        }

        var c = Operand(
            selector: third,
            instruction: instruction);

        var integer = opcode switch
        {
            0x148 => $"ExtractBits({a}, {b}, {c})",
            0x153 => $"min(min({a}, {b}), {c})",
            0x169 => $"{a} * {b}",
            0x346 => $"({a} << ({b} & 31u)) + {c}",
            0x347 => $"({a} + {b}) << ({c} & 31u)",
            0x36d => $"{a} + {b} + {c}",
            0x36f => $"({a} << ({b} & 31u)) | {c}",
            0x371 => $"({a} & {b}) | {c}",
            0x372 => $"{a} | {b} | {c}",
            var _ => null
        };

        if (integer != null)
        {
            _source.AppendLine(handler: $"if (active) {{ {target} = {integer}; }}");

            return;
        }

        var x = Modified(
            bits: a,
            instruction: instruction,
            index: 0);

        var y = Modified(
            bits: b,
            instruction: instruction,
            index: 1);

        var z = Modified(
            bits: c,
            instruction: instruction,
            index: 2);

        var value = opcode switch
        {
            0x103 => $"{x} + {y}", 0x110 => $"max({x}, {y})",
            0x12b => $"mad({x}, {y}, asfloat({target}))",
            0x14b => $"mad({x}, {y}, {z})",
            0x151 => $"min(min({x}, {y}), {z})",
            0x154 => $"max(max({x}, {y}), {z})",
            var _ => throw Unsupported(instruction: instruction)
        };

        if ((instruction.Word0 & 0x8000U) != 0)
        {
            value = $"saturate({value})";
        }

        _source.AppendLine(handler: $"if (active) {{ {target} = asuint({value}); }}");
    }

    private void EmitImage(
        Gfx10Instruction instruction)
    {
        var word = instruction.Word1;
        var address = word & 255U;
        var destination = (word >> 8) & 255U;
        var descriptor = ((word >> 16) & 31U) * 4U;
        var dmask = (instruction.Word0 >> 8) & 15U;

        if (instruction.Opcode == 8 && dmask == 15 && descriptor == _outputDescriptorBase && instruction.Bytes == 8)
        {
            var values = _narrow
                ? $"uint2({Vector(register: destination, instruction: instruction)}, {Vector(register: destination + 1, instruction: instruction)})"
                : $"uint4({Vector(register: destination, instruction: instruction)}, {Vector(register: destination + 1, instruction: instruction)}, "
                + $"{Vector(register: destination + 2, instruction: instruction)}, {Vector(register: destination + 3, instruction: instruction)})";

            _source.AppendLine(
                handler:
                $"{{ uint2 block = uint2({Vector(register: address, instruction: instruction)}, {Vector(register: address + 1, instruction: instruction)}); "
                + $"if (active && all(block < extent)) {{ OutputBlocks[block] = {values}; }} }}");

            return;
        }

        if (instruction.Opcode is not (0x47 or 0x57)
            || descriptor != _inputDescriptorBase
            || word >> 21 != 0
            || instruction.Bytes is not (8 or 12))
        {
            throw Unsupported(instruction: instruction);
        }

        var component = dmask switch
        {
            1 => "Red", 2 => "Green", 4 => "Blue", 8 => "Alpha", var _ => throw Unsupported(instruction: instruction)
        };

        var tail = instruction.Bytes == 12
            ? BinaryPrimitives.ReadUInt32LittleEndian(source: _code.AsSpan(start: instruction.Offset + 8))
            : 0U;

        uint x, y, packed = 0;

        if (instruction.Opcode == 0x57)
        {
            if (!_literalVectors.TryGetValue(
                    key: address,
                    value: out packed)
                || packed is not (0 or PackedOffsetX or PackedOffsetY or PackedOffsetXy))
            {
                throw Unsupported(instruction: instruction);
            }

            x = instruction.Bytes == 12
                ? tail & 255U
                : address + 1;

            y = instruction.Bytes == 12
                ? (tail >> 8) & 255U
                : address + 2;
        }
        else
        {
            x = address;

            y = instruction.Bytes == 12
                ? tail & 255U
                : address + 1;
        }

        _source.AppendLine(
            handler: $"if (active) {{ uint4 samples = asuint(InputTexture.Gather{component}(BlockSampler, "
            + $"float2(asfloat({Vector(register: x, instruction: instruction)}), asfloat({Vector(register: y, instruction: instruction)})), "
            + $"int2({packed & 255U}, {packed >> 8}))); ");

        for (var index = 0U; index < 4; index++)
        {
            _literalVectors.Remove(key: destination + index);

            _source.AppendLine(
                handler: $"{Vector(register: destination + index, instruction: instruction)} = samples[{index}];");
        }

        _source.AppendLine(value: "}");
    }

    private static string Compare(
        string a,
        string b,
        int opcode,
        Gfx10Instruction instruction)
    {
        var floating = opcode < 0xc0;

        var relation = floating
            ? opcode
            : opcode - 0xc0;

        var left = floating
            ? $"asfloat({a})"
            : a;

        var right = floating
            ? $"asfloat({b})"
            : b;

        return relation switch
        {
            1 => $"{left} < {right}", 2 => $"{left} == {right}",
            4 => $"{left} > {right}", 5 when floating => $"{left} < {right} || {left} > {right}",
            5 => $"{left} != {right}", 6 => $"{left} >= {right}", var _ => throw Unsupported(instruction: instruction)
        };
    }

    private static string Modified(
        string bits,
        Gfx10Instruction instruction,
        int index)
    {
        var value = $"asfloat({bits})";

        if ((instruction.Word0 & (1U << (8 + index))) != 0)
        {
            value = $"abs({value})";
        }

        return (instruction.Word1 & (1U << (29 + index))) != 0
            ? $"(-{value})"
            : value;
    }

    private string Operand(
        uint selector,
        Gfx10Instruction instruction)
    {
        if (TryConstant(
                selector: selector,
                instruction: instruction,
                value: out var constant))
        {
            return $"0x{constant:X8}u";
        }

        return selector >= FirstVector
            ? Vector(
                register: selector - FirstVector,
                instruction: instruction)
            : Scalar(
                register: selector,
                instruction: instruction);
    }

    private bool TryConstant(
        uint selector,
        Gfx10Instruction instruction,
        out uint value)
    {
        switch (selector)
        {
            case >= 128 and <= 192:

                value = selector - 128;

                return true;

            case >= 193 and <= 208:

                value = unchecked(192U - selector);

                return true;

            case >= 240 and <= 247:

                value = selector switch
                {
                    240 => 0x3f000000U, 241 => 0xbf000000U, 242 => 0x3f800000U, 243 => 0xbf800000U,
                    244 => 0x40000000U, 245 => 0xc0000000U, 246 => 0x40800000U, var _ => 0xc0800000U
                };

                return true;

            case LiteralSelector:

                value = BinaryPrimitives.ReadUInt32LittleEndian(
                    source: _code.AsSpan(start: instruction.Next - sizeof(uint)));

                return true;

            default:

                value = 0;

                return false;
        }
    }

    private string Vector(
        uint register,
        Gfx10Instruction instruction)
    {
        return register < _vectors
            ? $"v[{register}]"
            : throw Unsupported(instruction: instruction);
    }

    private string Scalar(
        uint register,
        Gfx10Instruction instruction)
    {
        return register == M0
            ? "relativeOffset"
            : register < _scalars
                ? $"s[{register}]"
                : throw Unsupported(instruction: instruction);
    }

    private string Mask(
        uint register,
        Gfx10Instruction instruction)
    {
        return register switch
        {
            Vcc => "vcc", Exec => "active", 193 => "true", 128 => "false",
            var _ when register < _scalars && (register & 1U) == 0 => $"masks[{register}]",
            var _ => throw Unsupported(instruction: instruction)
        };
    }

    private static NotSupportedException Unsupported(
        Gfx10Instruction instruction)
    {
        return new NotSupportedException(
            message: $"Native block lowering: {instruction.Encoding} opcode 0x{instruction.Opcode:X} "
            + $"at body byte 0x{instruction.Offset:X}, word 0x{instruction.Word0:X8}.");
    }
}
