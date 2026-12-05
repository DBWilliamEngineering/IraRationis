/*
 * @file PipelineResourceTable.cs
 * @description Reads bounded shader resource declarations from the PSV0 container part.
 * @author Damon William
 * @date 2026-12-04
 * @details Register space and storage shape come from PSV0 even when the console shader has no host bitcode.
 */

using System.Buffers.Binary;
using System.Collections.Immutable;
using IraRationis.Shaders.Containers.Models;

namespace IraRationis.Shaders.Containers;

public static class PipelineResourceTable
{
    private const string ValidationPart = "PSV0";
    private const int RuntimeSizeBytes = sizeof(uint);
    private const uint MinimumRuntimeBytes = 24;
    private const uint MaximumRuntimeBytes = 256;
    private const int ResourceTableHeaderBytes = 2 * sizeof(uint);
    private const uint RangeRecordBytes = 4 * sizeof(uint);
    private const uint ShapeRecordBytes = 6 * sizeof(uint);
    private const uint MaximumDeclarations = 4096;
    private const uint KnownResourceFlags = 1;

    public static ImmutableArray<PipelineResourceDeclaration> Read(ShaderContainer container)
    {
        ReadOnlySpan<byte> data = default;

        foreach (var part in container.Parts)
        {
            if (part.FourCC != ValidationPart)
            {
                continue;
            }

            if (!data.IsEmpty || part.Data.IsEmpty)
            {
                throw new InvalidDataException("PSV0 requires one nonempty validation part.");
            }

            data = part.Data.Span;
        }

        if (data.Length < RuntimeSizeBytes)
        {
            throw new InvalidDataException("PSV0 runtime header is missing.");
        }

        var runtimeBytes = Word(data, 0);

        if (runtimeBytes is < MinimumRuntimeBytes or > MaximumRuntimeBytes ||
            (runtimeBytes & (sizeof(uint) - 1)) != 0 ||
            runtimeBytes > data.Length - RuntimeSizeBytes - sizeof(uint))
        {
            throw new InvalidDataException("PSV0 runtime extent is invalid.");
        }

        var table = data[(RuntimeSizeBytes + (int)runtimeBytes)..];
        var count = Word(table, 0);

        if (count == 0)
        {
            return [];
        }

        if (count > MaximumDeclarations || table.Length < ResourceTableHeaderBytes)
        {
            throw new InvalidDataException("PSV0 resource table is truncated or over budget.");
        }

        var recordBytes = Word(table, sizeof(uint));

        if (recordBytes is not (RangeRecordBytes or ShapeRecordBytes) ||
            (ulong)count * recordBytes > (ulong)(table.Length - ResourceTableHeaderBytes))
        {
            throw new InvalidDataException("PSV0 resource record extent is invalid.");
        }

        var declarations = ImmutableArray.CreateBuilder<PipelineResourceDeclaration>((int)count);
        var records = table[ResourceTableHeaderBytes..];

        for (var index = 0; index < (int)count; index++)
        {
            var record = records[(index * (int)recordBytes)..];
            var type = (PipelineResourceType)Word(record, 0);
            var first = Word(record, 2 * sizeof(uint));
            var last = Word(record, 3 * sizeof(uint));
            var shape = recordBytes == ShapeRecordBytes
                ? (PipelineResourceShape)Word(record, 4 * sizeof(uint))
                : PipelineResourceShape.Unspecified;
            var flags = recordBytes == ShapeRecordBytes ? Word(record, 5 * sizeof(uint)) : 0;

            if (type is < PipelineResourceType.Sampler or > PipelineResourceType.StructuredUnorderedAccessWithCounter ||
                first > last || (flags & ~KnownResourceFlags) != 0 ||
                (recordBytes == ShapeRecordBytes && !MatchesShape(type, shape)))
            {
                throw new InvalidDataException($"PSV0 resource declaration {index} has an unsupported shape or range.");
            }

            declarations.Add(new PipelineResourceDeclaration(type, Word(record, sizeof(uint)), first, last, shape,
                flags));
        }

        return declarations.MoveToImmutable();
    }

    private static bool MatchesShape(PipelineResourceType type, PipelineResourceShape shape)
    {
        return type switch
        {
            PipelineResourceType.Sampler => shape == PipelineResourceShape.Sampler,
            PipelineResourceType.ConstantBuffer => shape == PipelineResourceShape.ConstantBuffer,
            PipelineResourceType.RawShaderResource =>
                shape is PipelineResourceShape.RawBuffer or PipelineResourceShape.AccelerationStructure,
            PipelineResourceType.RawUnorderedAccess =>
                shape == PipelineResourceShape.RawBuffer,
            PipelineResourceType.StructuredShaderResource or PipelineResourceType.StructuredUnorderedAccess
                or PipelineResourceType.StructuredUnorderedAccessWithCounter =>
                shape == PipelineResourceShape.StructuredBuffer,
            PipelineResourceType.TypedShaderResource =>
                shape is >= PipelineResourceShape.Texture1D and <= PipelineResourceShape.TypedBuffer
                    or PipelineResourceShape.TextureBuffer,
            PipelineResourceType.TypedUnorderedAccess =>
                shape is >= PipelineResourceShape.Texture1D and <= PipelineResourceShape.TypedBuffer
                    or PipelineResourceShape.FeedbackTexture2D or PipelineResourceShape.FeedbackTexture2DArray,
            _ => false
        };
    }

    private static uint Word(ReadOnlySpan<byte> bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
    }
}
