// /*
//  * @file Rdna2VertexFetchCompiler.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\VertexFetch\Rdna2VertexFetchCompiler.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using System.Globalization;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;
using IraRationis.Shaders.Raster.NativeInstructions;
using IraRationis.Shaders.VertexFetch.Models;

namespace IraRationis.Shaders.VertexFetch;

// A deliberately narrow semantic lowering pass. Match the entire live instruction
// sequence and its interfaces, not a container hash. Do not accept arbitrary
// instructions, modifiers, branch targets, signatures or resource layouts.
public static class Rdna2VertexFetchCompiler
{
    private const string PixelSource = """
                                       // P0 means the provoking vertex, not a perspective-interpolated value.
                                       // Convert each component to half precision toward zero, then unpack it
                                       // for the host render-target export. The result is not a packed integer.
                                       float HalfRtz(float value)
                                       {
                                           uint bits = asuint(value);
                                           uint sign = (bits >> 16) & 0x8000u;
                                           uint exponent = (bits >> 23) & 255u;
                                           uint mantissa = bits & 0x7fffffu;
                                           uint halfBits = sign;
                                           if (exponent == 255u)
                                           {
                                               halfBits |= 0x7c00u | (mantissa == 0u ? 0u : ((mantissa >> 13) | 0x0200u));
                                           }
                                           else if (exponent >= 143u)
                                           {
                                               halfBits |= 0x7bffu;
                                           }
                                           else if (exponent >= 113u)
                                           {
                                               halfBits |= ((exponent - 112u) << 10) | (mantissa >> 13);
                                           }
                                           else if (exponent >= 103u)
                                           {
                                               halfBits |= (mantissa | 0x800000u) >> (126u - exponent);
                                           }
                                           return f16tof32(halfBits);
                                       }
                                       float4 main(float4 position : SV_Position, nointerpolation float4 attribute : TEXCOORD0) : SV_Target0
                                       {
                                           return float4(HalfRtz(attribute.x), HalfRtz(attribute.y), HalfRtz(attribute.z), HalfRtz(attribute.w));
                                       }
                                       """;

    public static VertexFetchShaderPair Translate(
        ReadOnlyMemory<byte> vertex,
        ReadOnlyMemory<byte> pixel,
        ReadOnlyMemory<byte> root)
    {
        var vertexShader = ShaderContainer.Parse(memory: vertex);
        var pixelShader = ShaderContainer.Parse(memory: pixel);

        var fields = RecognizeVertexStage(vertexShader);
        RecognizePixelStage(pixelShader);
        (var register, var space) = ReadRoot(root: root);

        return new VertexFetchShaderPair(
            VertexSource: EmitVertex(
                register: register,
                space: space,
                position: fields.Position,
                attribute: fields.Attribute),
            PixelSource: PixelSource,
            Register: register,
            Space: space,
            Position: fields.Position,
            Attribute: fields.Attribute);
    }

    private static NativeProgram Single(
        ShaderContainer container,
        NativeShaderStage stage)
    {
        var programs = NativeProgramReader.Read(container: container);

        if (programs.Count != 1 || programs[index: 0].Stage != stage)
        {
            throw new NotSupportedException(message: $"Expected one native {stage} program.");
        }

        return programs[index: 0];
    }

    public static bool IsVertexStageCandidate(ReadOnlyMemory<byte> bytes)
    {
        try
        {
            var container = ShaderContainer.Parse(bytes);
            if (!HasCandidateShape(container, ShaderKind.Vertex, 1, 2))
            {
                return false;
            }
            _ = RecognizeVertexStage(container);
            return true;
        }
        catch (Exception exception) when (IsStageRefusal(exception))
        {
            return false;
        }
    }

    public static string? TryPreparePixelStage(ReadOnlyMemory<byte> bytes)
    {
        try
        {
            var container = ShaderContainer.Parse(bytes);
            if (!HasCandidateShape(container, ShaderKind.Pixel, 2, 1))
            {
                return null;
            }
            RecognizePixelStage(container);
            return PixelSource;
        }
        catch (Exception exception) when (IsStageRefusal(exception))
        {
            return null;
        }
    }

    private static bool HasCandidateShape(ShaderContainer container, ShaderKind stage, uint inputs, uint outputs)
    {
        var dxil = container.Part("DXIL");
        var input = container.Part("ISG1");
        var output = container.Part("OSG1");
        return dxil is not null && dxil.Data.Length >= 24
            && (Word(dxil.Data.Span, 0) >> 16) == (uint)stage
            && dxil.Data.Span.Slice(8, 4).SequenceEqual("DXIL"u8)
            && input is not null && input.Data.Length >= 8 && Word(input.Data.Span, 0) == inputs
            && output is not null && output.Data.Length >= 8 && Word(output.Data.Span, 0) == outputs;
    }

    private static bool IsStageRefusal(Exception exception)
    {
        return exception is InvalidDataException or NotSupportedException or ArgumentException
            or OverflowException or IOException;
    }

    private static (VertexFetchField Position, VertexFetchField Attribute) RecognizeVertexStage(ShaderContainer container)
    {
        RequireStageKind(container, ShaderKind.Vertex);
        ValidateSignature(container, "ISG1", [("SV_VertexID", 0U, 6U, 1U, 0U, 1U)]);
        ValidateSignature(container, "OSG1", [("SV_Position", 0U, 1U, 3U, 0U, 15U), ("TEXCOORD", 0U, 0U, 3U, 1U, 15U)]);
        return RecognizeVertex(Single(container, NativeShaderStage.Vertex));
    }

    private static void RecognizePixelStage(ShaderContainer container)
    {
        RequireStageKind(container, ShaderKind.Pixel);
        ValidateSignature(container, "ISG1", [("SV_Position", 0U, 1U, 3U, 0U, 15U), ("TEXCOORD", 0U, 0U, 3U, 1U, 15U)]);
        ValidateSignature(container, "OSG1", [("SV_Target", 0U, 64U, 3U, 0U, 15U)]);
        RecognizePixel(Single(container, NativeShaderStage.Pixel));
    }

    private static void RequireStageKind(ShaderContainer container, ShaderKind expected)
    {
        var program = container.Part("DXIL");
        if (program is null || program.Data.Length < 24 || (Word(program.Data.Span, 0) >> 16) != (uint)expected)
        {
            throw new NotSupportedException("Unexpected shader stage kind.");
        }
    }

    private static void ValidateSignature(ShaderContainer container, string tag,
        ReadOnlySpan<(string Name, uint Index, uint System, uint Component, uint Register, uint Mask)> expected)
    {
        var part = container.Part(tag) ?? throw new NotSupportedException($"Missing {tag} signature.");
        // Fast rejection prevents allocation and decompression of unrelated stages.
        if (part.Data.Length < 8 || Word(part.Data.Span, 0) != (uint)expected.Length
            || !ShaderSignature.Matches(ShaderSignature.Read(part.Data.Span), expected))
        {
            throw new NotSupportedException($"Unsupported {tag} semantic layout.");
        }
    }

    private static (uint Register, uint Space) ReadRoot(
        ReadOnlyMemory<byte> root)
    {
        var part = ShaderContainer
                .Parse(memory: root)
                .Part(fourCc: "RTS0")
            ?? throw new NotSupportedException(message: "Missing serialized root signature.");

        var data = part.Data.Span;

        // Version 1.1, one root SRV, all-stage visibility, no static samplers,
        // flags zero. Reject every other root layout until explicitly translated.
        if (data.Length != 48
            || Word(
                data: data,
                offset: 0)
            != 2
            || Word(
                data: data,
                offset: 4)
            != 1
            || Word(
                data: data,
                offset: 8)
            != 24
            || Word(
                data: data,
                offset: 12)
            != 0
            || Word(
                data: data,
                offset: 16)
            != 48
            || Word(
                data: data,
                offset: 20)
            != 0
            || Word(
                data: data,
                offset: 24)
            != 3
            || Word(
                data: data,
                offset: 28)
            != 0
            || Word(
                data: data,
                offset: 32)
            != 36
            || Word(
                data: data,
                offset: 44)
            != 0)
        {
            throw new NotSupportedException(message: "Expected a version 1.1 single-root-SRV signature.");
        }

        return (Word(
            data: data,
            offset: 36), Word(
            data: data,
            offset: 40));
    }

    private static void ValidateLayout(
        NativeProgram program,
        bool vertex)
    {
        var layout = program.RootLayout.AsSpan();
        var used = program.UsedResources.AsSpan();

        // One two-DWORD descriptor root at slot zero, user SGPR 8, table offset 0.
        if (!program.Wave64
            || program.LocalBytes != 0
            || layout.Length != 20
            || Word(
                data: layout,
                offset: 0)
            != 1
            || Word(
                data: layout,
                offset: 4)
            != 0
            || Word(
                data: layout,
                offset: 8)
            != 2
            || Word(
                data: layout,
                offset: 12)
            != 0
            || Word(
                data: layout,
                offset: 16)
            != 8
            || (vertex
                && (used.Length != 20
                    || Word(
                        data: used,
                        offset: 0)
                    != 0x100
                    || Word(
                        data: used,
                        offset: 4)
                    != 0
                    || Word(
                        data: used,
                        offset: 8)
                    != 0
                    || Word(
                        data: used,
                        offset: 12)
                    != 1
                    || Word(
                        data: used,
                        offset: 16)
                    != 0x804))
            || (!vertex && !used.IsEmpty))
        {
            throw new NotSupportedException(message: "Unsupported native user-data/resource layout.");
        }
    }

    private static (VertexFetchField Position, VertexFetchField Attribute) RecognizeVertex(
        NativeProgram program)
    {
        ValidateLayout(
            program: program,
            vertex: true);

        var reader = new Rdna2VertexFetchCompilerInstructionReader(code: program.Code);

        reader.SkipPrologue();

        // Build raw buffer descriptor from the two root SRV SGPRs. s2 holds
        // the unbounded record count; s3 fixes the buffer's data interpretation.
        reader.Expect(
            operation: "raw root SRV descriptor",
            words:
            [
                0xbe8303ff, 0x11014fac, 0xbe8203c1, 0xbe800308,
                0x8801ff09, 0x00010000
            ]);

        var position = ReadFetch(
            reader: ref reader,
            attribute: false);

        var attribute = ReadFetch(
            reader: ref reader,
            attribute: true);

        reader.Expect(
            operation: "position.w / wait / position and parameter exports",
            words:
            [
                0x7e0002f2, 0xbf8c3f70,
                0xf80008cf, 0x00030201, 0xf800020f, 0x07060504
            ]);

        reader.End();

        return (position, attribute);
    }

    private static VertexFetchField ReadFetch(
        ref Rdna2VertexFetchCompilerInstructionReader reader,
        bool attribute)
    {
        if (!attribute)
        {
            reader.Expect(
                operation: "initialize position",
                words: [0x7e020280]);
        }

        reader.Expect(
            operation: "load packed vertex-fetch header",
            words: [0xf4200100]);

        var operand = reader.Read();

        // Immediate byte offset, no scalar offset register. The two possible
        // headers are read from the same raw root view; allow differing offsets.
        if ((operand & 0xffe00000U) != 0xfa000000U || (operand & 3U) != 0)
        {
            throw new NotSupportedException(message: "Unsupported scalar buffer-load addressing.");
        }

        var offset = operand & 0x1fffffU;

        if (attribute)
        {
            reader.Expect(
                operation: "initialize attribute",
                words: [0x7e080280, 0x7e0a0280, 0x7e0c0280, 0x7e0e0280]);
        }
        else
        {
            reader.Expect(
                operation: "initialize position remainder",
                words: [0x7e040280, 0x7e060280]);
        }

        reader.Expect(
            operation: "wait / component count / branch",
            words:
            [
                0xbf8cc07f, 0x87058f04,
                attribute
                    ? 0xbf078405U
                    : 0xbf078305U,
                0xbf85000a
            ]);

        reader.Expect(
            operation: "extract byte stride and base",
            words:
            [
                0x90058304, 0x90048704, 0x8705bc05,
                0x8704ff04, 0x01fffffc
            ]);

        if (attribute)
        {
            reader.Expect(
                operation: "vertex ID * stride + base / load four DWORDs",
                words:
                [
                    0xd5690000, 0x00020005,
                    0x4a000004, 0xe0381000, 0x80000400
                ]);
        }
        else
        {
            reader.Expect(
                operation: "vertex ID * stride + base / load three DWORDs",
                words:
                [
                    0xd5690001, 0x00020005,
                    0x4a020204, 0xe03c1000, 0x80000101
                ]);
        }

        return new VertexFetchField(
            HeaderOffset: offset,
            Components: attribute
                ? 4U
                : 3U);
    }

    private static void RecognizePixel(
        NativeProgram program)
    {
        ValidateLayout(
            program: program,
            vertex: false);

        var reader = new Rdna2VertexFetchCompilerInstructionReader(code: program.Code);

        reader.SkipPrologue();

        const int pixelBodyBytes = 11 * sizeof(uint);
        var body = new RasterInstructionReader(code: reader.ReadBytes(length: pixelBodyBytes));

        body.Move32(
            destination: 124,
            source: 10);

        for (var component = 0U; component < 4U; component++)
        {
            body.InterpolateProvokingVertex(
                destination: 2U + component,
                attribute: 0,
                component: component);
        }

        body.ScalarNoOperation();
        body.ScalarNoOperation();

        body.PackHalfTowardZero(
            destination: 0,
            left: RasterInstructionReader.Vector(register: 2),
            rightVector: 3);

        body.PackHalfTowardZero(
            destination: 1,
            left: RasterInstructionReader.Vector(register: 4),
            rightVector: 5);

        body.Export(
            target: 0,
            first: 0,
            second: 1,
            third: 0,
            fourth: 0,
            done: true,
            compressed: true,
            validMask: true);

        reader.End();
    }

    private static string EmitVertex(
        uint register,
        uint space,
        VertexFetchField position,
        VertexFetchField attribute)
    {
        return string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $$"""
                       ByteAddressBuffer Guest : register(t{{register}}, space{{space}});
                       struct Varyings
                       {
                           float4 Position : SV_Position;
                           nointerpolation float4 Attribute : TEXCOORD0;
                       };
                       uint FetchAddress(uint header, uint vertexId)
                       {
                           return ((header >> 7) & 0x01fffffcu) + vertexId * ((header >> 3) & 60u);
                       }
                       Varyings main(uint vertexId : SV_VertexID)
                       {
                           uint p = Guest.Load({{position.HeaderOffset}}u);
                           uint a = Guest.Load({{attribute.HeaderOffset}}u);
                           float3 position = float3(0, 0, 0);
                           float4 attribute = float4(0, 0, 0, 0);
                           if ((p & 15u) == {{position.Components}}u)
                           {
                               position = asfloat(Guest.Load3(FetchAddress(p, vertexId)));
                           }
                           if ((a & 15u) == {{attribute.Components}}u)
                           {
                               attribute = asfloat(Guest.Load4(FetchAddress(a, vertexId)));
                           }
                           Varyings result;
                           result.Position = float4(position, 1.0f);
                           result.Attribute = attribute;
                           return result;
                       }
                       """);
    }

    // Compute the conservative source range required by this recognized shader.
    // The caller must obtain the header at the correct execution boundary;
    // recording-time CPU data is not proof of GPU-visible resource coherence.
    public static bool TryGetReadExtent(
        VertexFetchShaderPair pair,
        ReadOnlySpan<byte> header,
        uint firstVertex,
        uint vertexCount,
        ulong maximumBytes,
        out ulong bytes)
    {
        bytes = 0;

        if (vertexCount == 0 || (ulong)firstVertex + vertexCount - 1 > uint.MaxValue)
        {
            return false;
        }

        var last = (ulong)firstVertex + vertexCount - 1;

        foreach (var field in new[] { pair.Position, pair.Attribute })
        {
            if ((ulong)field.HeaderOffset + 4 > (ulong)header.Length)
            {
                return false;
            }

            bytes = Math.Max(
                val1: bytes,
                val2: (ulong)field.HeaderOffset + 4);

            var packed = Word(
                data: header,
                offset: (int)field.HeaderOffset);

            if ((packed & 15U) != field.Components)
            {
                continue;
            }

            var address = ((packed >> 7) & 0x01fffffcU) + last * ((packed >> 3) & 60U);

            if (address > uint.MaxValue || address + 4UL * field.Components > 1UL << 32)
            {
                return false;
            }

            bytes = Math.Max(
                val1: bytes,
                val2: address + 4UL * field.Components);
        }

        return bytes <= maximumBytes;
    }

    // Synthetic instruction fixture with different header offsets and an
    // independently constructed root layout. No title container is embedded.
    public static VertexFetchShaderPair VerifySyntheticRecognition()
    {
        ShaderSignatureContracts.Verify();
        var layout = Words(words: [1, 0, 2, 0, 8]);
        var used = Words(words: [0x100, 0, 0, 1, 0x804]);

        var vertexCode = Words(
            words:
            [
                0xd5800000, 0x03fc0000, 0, 0xbfa00000,
                0xbe8303ff, 0x11014fac, 0xbe8203c1, 0xbe800308, 0x8801ff09, 0x00010000,
                0x7e020280, 0xf4200100, 0xfa000020, 0x7e040280, 0x7e060280,
                0xbf8cc07f, 0x87058f04, 0xbf078305, 0xbf85000a, 0x90058304, 0x90048704,
                0x8705bc05, 0x8704ff04, 0x01fffffc, 0xd5690001, 0x00020005, 0x4a020204,
                0xe03c1000, 0x80000101,
                0xf4200100, 0xfa000024, 0x7e080280, 0x7e0a0280, 0x7e0c0280, 0x7e0e0280,
                0xbf8cc07f, 0x87058f04, 0xbf078405, 0xbf85000a, 0x90058304, 0x90048704,
                0x8705bc05, 0x8704ff04, 0x01fffffc, 0xd5690000, 0x00020005, 0x4a000004,
                0xe0381000, 0x80000400, 0x7e0002f2, 0xbf8c3f70, 0xf80008cf, 0x00030201,
                0xf800020f, 0x07060504, 0xbf810000, 0xbf9f0000
            ]);

        var pixelCode = Words(
            words:
            [
                0xbefc030a, 0xc80a0002, 0xc80e0102, 0xc8120202, 0xc8160302,
                0xbf800000, 0xbf800000, 0x5e000702, 0x5e020b04, 0xf8001c0f, 0x00000100, 0xbf810000
            ]);

        var vertex = new NativeProgram(
            Stage: NativeShaderStage.Vertex,
            Wave64: true,
            VectorRegisters: 8,
            ScalarRegisters: 12,
            LocalBytes: 0,
            RootLayout: layout,
            UsedResources: used,
            Threads: null,
            Code: vertexCode);

        var pixel = new NativeProgram(
            Stage: NativeShaderStage.Pixel,
            Wave64: true,
            VectorRegisters: 6,
            ScalarRegisters: 13,
            LocalBytes: 0,
            RootLayout: layout,
            UsedResources: [],
            Threads: null,
            Code: pixelCode);

        var fields = RecognizeVertex(program: vertex);

        RecognizePixel(program: pixel);

        if (fields.Position
            != new VertexFetchField(
                HeaderOffset: 32,
                Components: 3)
            || fields.Attribute
            != new VertexFetchField(
                HeaderOffset: 36,
                Components: 4))
        {
            throw new InvalidOperationException(message: "Synthetic vertex fetch recognition failed.");
        }

        const int firstInterpolation = sizeof(uint);

        foreach (var operandByte in new[] { firstInterpolation, firstInterpolation + 2 })
        {
            var modified = (byte[])pixelCode.Clone();
            modified[operandByte] ^= 2;

            try
            {
                RecognizePixel(program: pixel with { Code = modified });

                throw new InvalidOperationException(message: "Unsupported P0 interpolation variation was accepted.");
            }
            catch (NotSupportedException)
            {
            }
        }

        return new VertexFetchShaderPair(
            VertexSource: EmitVertex(
                register: 7,
                space: 2,
                position: fields.Position,
                attribute: fields.Attribute),
            PixelSource: PixelSource,
            Register: 7,
            Space: 2,
            Position: fields.Position,
            Attribute: fields.Attribute);
    }

    private static byte[] Words(
        ReadOnlySpan<uint> words)
    {
        var bytes = new byte[checked(words.Length * 4)];

        for (var index = 0; index < words.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: bytes.AsSpan(start: index * 4),
                value: words[index: index]);
        }

        return bytes;
    }

    internal static uint Word(
        ReadOnlySpan<byte> data,
        int offset)
    {
        if (offset < 0 || offset > data.Length - 4)
        {
            throw new InvalidDataException(message: "Truncated shader metadata.");
        }

        return BinaryPrimitives.ReadUInt32LittleEndian(
            source: data.Slice(
                start: offset,
                length: 4));
    }
}
