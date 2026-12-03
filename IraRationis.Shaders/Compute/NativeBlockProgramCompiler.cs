// SPDX-License-Identifier: GPL-3.0-or-later
// Independent lowering of a bounded GFX10 image-to-block compute subset.
// Native program identities admit only the reviewed instruction and resource contracts.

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
    private const uint PackedOffsetXY = PackedOffsetX | PackedOffsetY;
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

    private NativeBlockProgramCompiler(byte[] code, uint vectors, uint scalars, bool narrow,
        NativeTextureBlockLayout layout)
    {
        _code = code;
        _vectors = vectors;
        _scalars = scalars;
        _narrow = narrow;
        _layout = layout;
    }

    public static bool IsSupportedContainer(string hash)
    {
        return hash is AlphaBc1Container or OpaqueBc1Container or TwoChannelContainer;
    }

    public static bool IsNarrow(string hash)
    {
        return hash is AlphaBc1Container or OpaqueBc1Container;
    }

    public static bool TryMatch(string containerHash, NativeProgram program, out NativeTextureBlockLayout layout)
    {
        layout = default;
        var (nativeHash, vectors, scalars) = containerHash switch
        {
            AlphaBc1Container => (AlphaNative, 136U, 24U),
            OpaqueBc1Container => (OpaqueNative, 77U, 22U),
            TwoChannelContainer => (TwoChannelNative, 46U, 18U),
            _ => (string.Empty, 0U, 0U)
        };

        if (nativeHash.Length == 0 || program.VectorRegisters != vectors || program.ScalarRegisters != scalars ||
            Convert.ToHexString(SHA256.HashData(program.Code)) != nativeHash ||
            !NativeTextureBlockLayout.TryReadCandidate(program, out var candidate, out var outputRegister) ||
            candidate.InputOffset != 0 || candidate.ConstantsOffset != 96 ||
            (IsNarrow(containerHash)
                ? outputRegister != 6 || candidate.OutputOffset != 64
                : outputRegister != 7 || candidate.OutputOffset != 32))
        {
            return false;
        }

        layout = candidate;

        return true;
    }

    public static string Lower(string containerHash, NativeProgram program)
    {
        if (!TryMatch(containerHash, program, out var layout) ||
            !Rdna2EntryPrelude.TrySkip(program.Code, out var entry))
        {
            throw new NotSupportedException("Native block encoder identity, metadata or entry prelude mismatch.");
        }

        return new NativeBlockProgramCompiler(program.Code.AsSpan(entry).ToArray(), program.VectorRegisters,
            program.ScalarRegisters, IsNarrow(containerHash), layout).EmitProgram();
    }

    private string EmitProgram()
    {
        var instructions = Gfx10ControlFlow.Decode(_code);

        if (instructions.Length is 0 or > MaximumInstructions ||
            !instructions.Any(static instruction => instruction.Flow == Gfx10Flow.End))
        {
            throw new NotSupportedException("Native block instruction budget or endpgm contract.");
        }

        var leaders = new HashSet<int> { instructions[0].Offset };

        foreach (var instruction in instructions)
        {
            if (instruction.Flow is Gfx10Flow.Jump or Gfx10Flow.Conditional)
            {
                leaders.Add(instruction.Target);
            }

            if (instruction.Flow == Gfx10Flow.Conditional)
            {
                leaders.Add(instruction.Next);
            }
        }

        for (var index = 1; index < instructions.Length; index++)
        {
            var prior = instructions[index - 1];

            if (prior.Flow != Gfx10Flow.Next || prior.Next != instructions[index].Offset)
            {
                leaders.Add(instructions[index].Offset);
            }
        }

        _source.AppendLine($$"""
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

            if (leaders.Contains(instruction.Offset))
            {
                // Constants used as gather offsets must have a dominating definition in this block.
                _literalVectors.Clear();
                _source.AppendLine($"{(index == 0 ? "if" : "else if")} (pc == {instruction.Offset}u) {{");
            }

            Emit(instruction);

            if (index + 1 == instructions.Length || leaders.Contains(instructions[index + 1].Offset))
            {
                if (instruction.Flow == Gfx10Flow.Next)
                {
                    _source.AppendLine($"pc = {instruction.Next}u;");
                }

                _source.AppendLine("}");
            }
        }

        _source.AppendLine("else { done = true; } } }");

        return _source.ToString();
    }

    private void Emit(Gfx10Instruction instruction)
    {
        switch (instruction.Encoding)
        {
            case Gfx10Encoding.Sopp:
                EmitFlow(instruction);

                break;

            case Gfx10Encoding.Sop1 or Gfx10Encoding.Sop2 or Gfx10Encoding.Sopc or Gfx10Encoding.Sopk:
                EmitScalar(instruction);

                break;

            case Gfx10Encoding.Smem:
                EmitMemory(instruction);

                break;

            case Gfx10Encoding.Vop1 or Gfx10Encoding.Vop2 or Gfx10Encoding.Vopc:
                EmitVector(instruction);

                break;

            case Gfx10Encoding.Vop3:
                EmitExtended(instruction);

                break;

            case Gfx10Encoding.Mimg:
                EmitImage(instruction);

                break;

            default:
                throw Unsupported(instruction);
        }
    }

    private void EmitFlow(Gfx10Instruction instruction)
    {
        switch (instruction.Opcode)
        {
            case 0 or 0xc or 0x20:
                // Host typed image/CBV operations have synchronous instruction dependencies.
                return;

            case 1:
                _source.AppendLine("done = true;");

                return;

            case 2:
                _source.AppendLine($"pc = {instruction.Target}u;");

                return;
        }

        var condition = instruction.Opcode switch
        {
            4 => "!(sccIsMask ? AnyLane(sccMask, lane) : scc)",
            7 => "AnyLane(vcc, lane)",
            8 => "!AnyLane(active, lane)",
            _ => throw Unsupported(instruction)
        };

        _source.AppendLine($"pc = {condition} ? {instruction.Target}u : {instruction.Next}u;");
    }

    private void EmitScalar(Gfx10Instruction instruction)
    {
        var word = instruction.Word0;
        var first = word & 255U;
        var second = (word >> 8) & 255U;
        var destination = (word >> 16) & 127U;
        var opcode = instruction.Opcode;

        switch (instruction.Encoding)
        {
            case Gfx10Encoding.Sop1 when opcode == 4:
                _source.AppendLine($"{Mask(destination, instruction)} = {Mask(first, instruction)};");

                return;

            case Gfx10Encoding.Sop1 when opcode == 0x24:
                _source.AppendLine($"{{ bool previous = active; active = previous && {Mask(first, instruction)}; " +
                                   $"{Mask(destination, instruction)} = previous; sccMask = active; sccIsMask = true; }}");

                return;

            case Gfx10Encoding.Sop1 when opcode is 3 or 0xb:
                if (destination != Null)
                {
                    var operand = Operand(first, instruction);
                    var value = opcode == 3 ? operand : $"reversebits({operand})";
                    _source.AppendLine($"{Scalar(destination, instruction)} = {value};");
                }

                return;

            case Gfx10Encoding.Sopk when opcode == 0:
                _source.AppendLine($"{Scalar(destination, instruction)} = 0x{unchecked((uint)(short)word):X8}u;");

                return;

            case Gfx10Encoding.Sopc when opcode == 6:
                _source.AppendLine(
                    $"scc = {Operand(first, instruction)} == {Operand(second, instruction)}; sccIsMask = false;");

                return;

            case Gfx10Encoding.Sop2 when opcode == 2:
                _source.AppendLine($"{{ uint a = {Operand(first, instruction)}, b = {Operand(second, instruction)}; " +
                                   $"uint sum = a + b; {Scalar(destination, instruction)} = sum; " +
                                   "scc = ((~(a ^ b) & (a ^ sum)) & 0x80000000u) != 0u; sccIsMask = false; }");

                return;

            case Gfx10Encoding.Sop2 when opcode is 0xf or 0x11 or 0x13 or 0x15:
                var left = Mask(first, instruction);
                var right = Mask(second, instruction);
                var expression = opcode switch
                {
                    0xf => $"{left} && {right}", 0x11 => $"{left} || {right}",
                    0x13 => $"{left} != {right}", _ => $"{left} && !{right}"
                };
                _source.AppendLine($"{{ bool result = {expression}; {Mask(destination, instruction)} = result; " +
                                   "sccMask = result; sccIsMask = true; }");

                return;

            default:
                throw Unsupported(instruction);
        }
    }

    private void EmitMemory(Gfx10Instruction instruction)
    {
        var word = instruction.Word0;
        var offset = instruction.Word1 & 0x1fffffU;
        var destination = (word >> 6) & 127U;
        var descriptor = (word & 63U) * 2U;

        if ((instruction.Word1 & 0xffe00000U) != 0xfa000000U || destination >= _scalars)
        {
            throw Unsupported(instruction);
        }

        if (instruction.Opcode == 2 && descriptor == DefaultTableBase && offset == _layout.ConstantsOffset &&
            destination + 4 <= _scalars)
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

        if (instruction.Opcode == 8 && descriptor == _constantDescriptorBase &&
            offset is ConstantOffsetX or ConstantOffsetZ)
        {
            _source.AppendLine(
                $"{Scalar(destination, instruction)} = GuestConstants.{(offset == ConstantOffsetX ? "x" : "z")};");

            return;
        }

        throw Unsupported(instruction);
    }

    private void EmitVector(Gfx10Instruction instruction)
    {
        var word = instruction.Word0;
        var selector = word & SelectorMask;
        var opcode = instruction.Opcode;

        if (instruction.Encoding == Gfx10Encoding.Vopc)
        {
            var left = Operand(selector, instruction);
            var right = Vector((word >> 9) & 255U, instruction);
            var cmpx = opcode is >= 0x10 and <= 0x1f or >= 0xd0 and <= 0xdf;
            var relation = cmpx ? opcode - 0x10 : opcode;
            var target = cmpx ? "active" : "vcc";
            _source.AppendLine($"{target} = active && ({Compare(left, right, relation, instruction)});");

            return;
        }

        if (instruction.Encoding == Gfx10Encoding.Vop1 && opcode == 0)
        {
            return;
        }

        var destination = (word >> 17) & 255U;
        var targetRegister = Vector(destination, instruction);
        var first = Operand(selector, instruction);
        _literalVectors.Remove(destination);
        string expression;

        if (instruction.Encoding == Gfx10Encoding.Vop1)
        {
            if (opcode == 0x65 && selector >= FirstVector)
            {
                _literalVectors.Remove(selector - FirstVector);
                _source.AppendLine(
                    $"if (active) {{ uint temporary = {targetRegister}; {targetRegister} = {first}; {first} = temporary; }}");

                return;
            }

            if (opcode == 1 && TryConstant(selector, instruction, out var constant))
            {
                _literalVectors[destination] = constant;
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
                _ => throw Unsupported(instruction)
            };
        }
        else
        {
            var right = Vector((word >> 9) & 255U, instruction);

            if (opcode == 0x28)
            {
                _source.AppendLine($"if (active) {{ uint a = {first}, b = {right}, carry = vcc ? 1u : 0u; " +
                                   $"uint sum = a + b; uint result = sum + carry; vcc = sum < a || result < sum; {targetRegister} = result; }}");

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
                _ => throw Unsupported(instruction)
            };
        }

        _source.AppendLine($"if (active) {{ {targetRegister} = {expression}; }}");
    }

    private void EmitExtended(Gfx10Instruction instruction)
    {
        var word = instruction.Word1;
        var destination = instruction.Word0 & 255U;
        var first = word & SelectorMask;
        var second = (word >> 9) & SelectorMask;
        var third = (word >> 18) & SelectorMask;
        var opcode = instruction.Opcode;
        var a = Operand(first, instruction);
        var b = Operand(second, instruction);

        if (opcode is 4 or 5 or 0xc2 or 0xc4)
        {
            _source.AppendLine($"{Mask(destination, instruction)} = active && ({Compare(a, b, opcode, instruction)});");

            return;
        }

        var target = Vector(destination, instruction);
        _literalVectors.Remove(destination);

        if (opcode == 0x101)
        {
            _source.AppendLine($"if (active) {{ {target} = {Mask(third, instruction)} ? {b} : {a}; }}");

            return;
        }

        var c = Operand(third, instruction);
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
            _ => null
        };

        if (integer != null)
        {
            _source.AppendLine($"if (active) {{ {target} = {integer}; }}");

            return;
        }

        var x = Modified(a, instruction, 0);
        var y = Modified(b, instruction, 1);
        var z = Modified(c, instruction, 2);
        var value = opcode switch
        {
            0x103 => $"{x} + {y}", 0x110 => $"max({x}, {y})",
            0x12b => $"mad({x}, {y}, asfloat({target}))",
            0x14b => $"mad({x}, {y}, {z})",
            0x151 => $"min(min({x}, {y}), {z})",
            0x154 => $"max(max({x}, {y}), {z})",
            _ => throw Unsupported(instruction)
        };

        if ((instruction.Word0 & 0x8000U) != 0)
        {
            value = $"saturate({value})";
        }

        _source.AppendLine($"if (active) {{ {target} = asuint({value}); }}");
    }

    private void EmitImage(Gfx10Instruction instruction)
    {
        var word = instruction.Word1;
        var address = word & 255U;
        var destination = (word >> 8) & 255U;
        var descriptor = ((word >> 16) & 31U) * 4U;
        var dmask = (instruction.Word0 >> 8) & 15U;

        if (instruction.Opcode == 8 && dmask == 15 && descriptor == _outputDescriptorBase &&
            instruction.Bytes == 8)
        {
            var values = _narrow
                ? $"uint2({Vector(destination, instruction)}, {Vector(destination + 1, instruction)})"
                : $"uint4({Vector(destination, instruction)}, {Vector(destination + 1, instruction)}, " +
                  $"{Vector(destination + 2, instruction)}, {Vector(destination + 3, instruction)})";
            _source.AppendLine(
                $"{{ uint2 block = uint2({Vector(address, instruction)}, {Vector(address + 1, instruction)}); " +
                $"if (active && all(block < extent)) {{ OutputBlocks[block] = {values}; }} }}");

            return;
        }

        if (instruction.Opcode is not (0x47 or 0x57) || descriptor != _inputDescriptorBase ||
            word >> 21 != 0 || instruction.Bytes is not (8 or 12))
        {
            throw Unsupported(instruction);
        }

        var component = dmask switch
        {
            1 => "Red", 2 => "Green", 4 => "Blue", 8 => "Alpha", _ => throw Unsupported(instruction)
        };
        var tail = instruction.Bytes == 12
            ? BinaryPrimitives.ReadUInt32LittleEndian(_code.AsSpan(instruction.Offset + 8))
            : 0U;
        uint x, y, packed = 0;

        if (instruction.Opcode == 0x57)
        {
            if (!_literalVectors.TryGetValue(address, out packed) ||
                packed is not (0 or PackedOffsetX or PackedOffsetY or PackedOffsetXY))
            {
                throw Unsupported(instruction);
            }

            x = instruction.Bytes == 12 ? tail & 255U : address + 1;
            y = instruction.Bytes == 12 ? (tail >> 8) & 255U : address + 2;
        }
        else
        {
            x = address;
            y = instruction.Bytes == 12 ? tail & 255U : address + 1;
        }

        _source.AppendLine($"if (active) {{ uint4 samples = asuint(InputTexture.Gather{component}(BlockSampler, " +
                           $"float2(asfloat({Vector(x, instruction)}), asfloat({Vector(y, instruction)})), " +
                           $"int2({packed & 255U}, {packed >> 8}))); ");

        for (var index = 0U; index < 4; index++)
        {
            _literalVectors.Remove(destination + index);
            _source.AppendLine($"{Vector(destination + index, instruction)} = samples[{index}];");
        }

        _source.AppendLine("}");
    }

    private static string Compare(string a, string b, int opcode, Gfx10Instruction instruction)
    {
        var floating = opcode < 0xc0;
        var relation = floating ? opcode : opcode - 0xc0;
        var left = floating ? $"asfloat({a})" : a;
        var right = floating ? $"asfloat({b})" : b;

        return relation switch
        {
            1 => $"{left} < {right}", 2 => $"{left} == {right}",
            4 => $"{left} > {right}", 5 when floating => $"{left} < {right} || {left} > {right}",
            5 => $"{left} != {right}", 6 => $"{left} >= {right}", _ => throw Unsupported(instruction)
        };
    }

    private static string Modified(string bits, Gfx10Instruction instruction, int index)
    {
        var value = $"asfloat({bits})";

        if ((instruction.Word0 & (1U << (8 + index))) != 0)
        {
            value = $"abs({value})";
        }

        return (instruction.Word1 & (1U << (29 + index))) != 0 ? $"(-{value})" : value;
    }

    private string Operand(uint selector, Gfx10Instruction instruction)
    {
        if (TryConstant(selector, instruction, out var constant))
        {
            return $"0x{constant:X8}u";
        }

        return selector >= FirstVector ? Vector(selector - FirstVector, instruction) : Scalar(selector, instruction);
    }

    private bool TryConstant(uint selector, Gfx10Instruction instruction, out uint value)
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
                    244 => 0x40000000U, 245 => 0xc0000000U, 246 => 0x40800000U, _ => 0xc0800000U
                };

                return true;

            case LiteralSelector:
                value = BinaryPrimitives.ReadUInt32LittleEndian(_code.AsSpan(instruction.Next - sizeof(uint)));

                return true;

            default:
                value = 0;

                return false;
        }
    }

    private string Vector(uint register, Gfx10Instruction instruction)
    {
        return register < _vectors ? $"v[{register}]" : throw Unsupported(instruction);
    }

    private string Scalar(uint register, Gfx10Instruction instruction)
    {
        return register == M0 ? "relativeOffset" :
            register < _scalars ? $"s[{register}]" : throw Unsupported(instruction);
    }

    private string Mask(uint register, Gfx10Instruction instruction)
    {
        return register switch
        {
            Vcc => "vcc", Exec => "active", 193 => "true", 128 => "false",
            _ when register < _scalars && (register & 1U) == 0 => $"masks[{register}]",
            _ => throw Unsupported(instruction)
        };
    }

    private static NotSupportedException Unsupported(Gfx10Instruction instruction)
    {
        return new NotSupportedException(
            $"Native block lowering: {instruction.Encoding} opcode 0x{instruction.Opcode:X} " +
            $"at body byte 0x{instruction.Offset:X}, word 0x{instruction.Word0:X8}.");
    }
}
