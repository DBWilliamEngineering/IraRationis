/*
 * @file MeshletBuffer.cs
 * @description Validates and exposes the captured stencil meshlet stream without allocations.
 * @author Damon William
 * @date 2026-11-29
 *
 * @details Layout derived from the captured RDNA2 mesh program at 0x0068-0x0124
 * and 0x06BC-0x070C. It is not a generic Xbox meshlet file format.
 */

using System.Buffers.Binary;

namespace IraRationis.Shaders.Mesh;

public readonly record struct MeshletRange(
    int VertexCount,
    int PrimitiveCount,
    int VertexReferenceOffset,
    int PrimitiveOffset);

public readonly record struct MeshletStatistics(
    int Groups,
    int VertexReferences,
    int Primitives,
    int CulledPrimitives,
    uint MaximumVertexReference);

public static class MeshletBuffer
{
    private const int HeaderBytes = 12;
    private const int RecordBytes = 16;
    private const int CountMask = 0x1FFFF;

    public static bool TryGetGroupCount(ReadOnlySpan<byte> data, out int groups)
    {
        groups = 0;

        if (data.Length < HeaderBytes)
        {
            return false;
        }

        var count = (int)(ReadWord(data, 0) & CountMask);

        if (count == 0 || HeaderBytes + (long)count * RecordBytes > data.Length)
        {
            return false;
        }

        groups = count;

        return true;
    }

    public static bool TryGetRange(ReadOnlySpan<byte> data, int group, out MeshletRange range)
    {
        range = default;

        if (!TryGetGroupCount(data, out var groups) || (uint)group >= (uint)groups)
        {
            return false;
        }

        return TryGetRangeCore(data, group, groups, data.Length, out range);
    }

    // Header/record inspection only. The claimed storage extent is checked but
    // never used to access bytes outside the supplied span.
    public static bool TryGetRequiredExtent(ReadOnlySpan<byte> data, int storageLength, out int requiredBytes)
    {
        requiredBytes = 0;

        if (storageLength < data.Length || !TryGetGroupCount(data, out var groups))
        {
            return false;
        }

        var required = HeaderBytes + groups * RecordBytes;

        for (var group = 0; group < groups; group++)
        {
            if (!TryGetRangeCore(data, group, groups, storageLength, out var range))
            {
                return false;
            }

            required = Math.Max(required, range.PrimitiveOffset + range.PrimitiveCount * sizeof(uint));
            required = Math.Max(required, range.VertexReferenceOffset + range.VertexCount * sizeof(ushort));
        }

        requiredBytes = required;

        return true;
    }

    private static bool TryGetRangeCore(ReadOnlySpan<byte> data, int group, int groups, int storageLength,
        out MeshletRange range)
    {
        range = default;
        var recordOffset = HeaderBytes + group * RecordBytes;
        var first = ReadWord(data, recordOffset);
        var second = ReadWord(data, recordOffset + sizeof(uint));
        var vertices = (int)(first & 127U) + 1;
        var primitives = (int)((first >> 7) & 127U) + 1;

        // The shader combines overflow bits from the first word with the
        // two 16-bit stream indices from the second word.
        var streamBase = HeaderBytes + (long)groups * RecordBytes;
        var primitiveIndex = ((first << 1) & 0x10000U) | (second >> 16);
        var referenceIndex = ((first << 2) & 0x10000U) | (second & 0xFFFFU);
        var primitiveBytes = (long)ReadWord(data, 4) * sizeof(uint);
        var referenceBase = streamBase + primitiveBytes;
        var primitiveOffset = streamBase + (long)primitiveIndex * sizeof(uint);
        var referenceOffset = referenceBase + (long)referenceIndex * sizeof(ushort);

        // Reject noncanonical or truncated streams instead of reproducing
        // the hardware's unchecked address arithmetic or fallback group 0.
        if (referenceBase > storageLength ||
            primitiveOffset + (long)primitives * sizeof(uint) > referenceBase ||
            referenceOffset + (long)vertices * sizeof(ushort) > storageLength)
        {
            return false;
        }

        range = new MeshletRange(vertices, primitives, (int)referenceOffset, (int)primitiveOffset);

        return true;
    }

    public static bool TrySummarize(ReadOnlySpan<byte> data, out MeshletStatistics statistics)
    {
        statistics = default;

        if (!TryGetGroupCount(data, out var groups))
        {
            return false;
        }

        var vertexReferences = 0;
        var primitives = 0;
        var culled = 0;
        uint maximumReference = 0;

        for (var group = 0; group < groups; group++)
        {
            if (!TryGetRangeCore(data, group, groups, data.Length, out var range))
            {
                return false;
            }

            vertexReferences += range.VertexCount;
            primitives += range.PrimitiveCount;

            for (var index = 0; index < range.VertexCount; index++)
            {
                var offset = range.VertexReferenceOffset + index * sizeof(ushort);
                var reference = BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
                maximumReference = Math.Max(maximumReference, reference);
            }

            for (var index = 0; index < range.PrimitiveCount; index++)
            {
                var packed = ReadWord(data, range.PrimitiveOffset + index * sizeof(uint));

                // Invalid local corners are exported with the native cull bit.
                // Count rather than reject those primitives.
                if (!MeshPrimitivePacking.TryDecodeTriangle(packed, range.VertexCount, out _))
                {
                    culled++;
                }
            }
        }

        statistics = new MeshletStatistics(groups, vertexReferences, primitives, culled, maximumReference);

        return true;
    }

    public static bool TryGetMaximumVertexReference(ReadOnlySpan<byte> data, int expectedGroups, out uint maximum)
    {
        maximum = 0;

        if (!TryGetGroupCount(data, out var groups) || groups != expectedGroups)
        {
            return false;
        }

        for (var group = 0; group < groups; group++)
        {
            if (!TryGetRangeCore(data, group, groups, data.Length, out var range))
            {
                return false;
            }

            var references = data.Slice(range.VertexReferenceOffset, range.VertexCount * sizeof(ushort));

            for (var offset = 0; offset < references.Length; offset += sizeof(ushort))
            {
                maximum = Math.Max(maximum, BinaryPrimitives.ReadUInt16LittleEndian(references[offset..]));
            }
        }

        return true;
    }

    public static void VerifyContract()
    {
        // One meshlet, one triangle, three references. The packed triangle
        // stream starts after the 12-byte header and 16-byte meshlet record.
        Span<byte> data = stackalloc byte[38];

        data.Clear();

        BinaryPrimitives.WriteUInt32LittleEndian(data, 0x80000001U);
        BinaryPrimitives.WriteUInt32LittleEndian(data[4..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data[12..], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(data[28..], (1U << 7) | (2U << 14));
        BinaryPrimitives.WriteUInt16LittleEndian(data[32..], 7);
        BinaryPrimitives.WriteUInt16LittleEndian(data[34..], 9);
        BinaryPrimitives.WriteUInt16LittleEndian(data[36..], 11);

        if (!TryGetRange(data, 0, out var range) ||
            range != new MeshletRange(3, 1, 32, 28) ||
            !TryGetMaximumVertexReference(data, 1, out var maximum) || maximum != 11 ||
            TryGetMaximumVertexReference(data, 2, out _) ||
            TryGetMaximumVertexReference(data[..^1], 1, out _) ||
            !TrySummarize(data, out var statistics) ||
            statistics != new MeshletStatistics(1, 3, 1, 0, 11) ||
            TryGetRange(data, 1, out _) || TrySummarize(data[..^1], out _))
        {
            throw new InvalidOperationException("Meshlet buffer layout contract failed.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(data[28..], 3);

        if (!TrySummarize(data, out var culled) || culled.CulledPrimitives != 1)
        {
            throw new InvalidOperationException("Meshlet primitive culling contract failed.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(data[4..], uint.MaxValue);

        if (TrySummarize(data, out _))
        {
            throw new InvalidOperationException("Meshlet stream bounds contract failed.");
        }

        VerifyLargeStream();
    }

    private static void VerifyLargeStream()
    {
        // Authored 130-group stream exceeds the old 64 KiB evidence limit.
        const int groups = 130;
        const int elementsPerGroup = 128;
        const int elementCount = groups * elementsPerGroup;
        const int primitiveBase = HeaderBytes + groups * RecordBytes;
        const int referenceBase = primitiveBase + elementCount * sizeof(uint);
        const int bytes = referenceBase + elementCount * sizeof(ushort);
        var data = new byte[bytes];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 0x80000000U | groups);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), elementCount);

        for (var group = 0; group < groups; group++)
        {
            var first = group * elementsPerGroup;
            var record = data.AsSpan(HeaderBytes + group * RecordBytes, RecordBytes);
            BinaryPrimitives.WriteUInt32LittleEndian(record, 127U | (127U << 7));
            BinaryPrimitives.WriteUInt32LittleEndian(record[4..], ((uint)first << 16) | (uint)first);
        }

        for (var index = 0; index < elementCount; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(primitiveBase + index * sizeof(uint)),
                (1U << 7) | (2U << 14));
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(referenceBase + index * sizeof(ushort)),
                (ushort)index);
        }

        if (!TryGetRequiredExtent(data.AsSpan(0, 64 * 1024), bytes, out var required) || required != bytes ||
            TryGetRequiredExtent(data.AsSpan(0, primitiveBase), bytes - 1, out _) ||
            TryGetRequiredExtent(data.AsSpan(0, primitiveBase - 1), bytes, out _) ||
            TryGetMaximumVertexReference(data.AsSpan(0, 64 * 1024), groups, out _) ||
            !TryGetMaximumVertexReference(data, groups, out var maximum) || maximum != elementCount - 1 ||
            !TrySummarize(data, out var statistics) || statistics.Groups != groups ||
            statistics.VertexReferences != elementCount || statistics.Primitives != elementCount)
        {
            throw new InvalidOperationException("Large meshlet stream extent or truncation contract failed.");
        }
    }

    private static uint ReadWord(ReadOnlySpan<byte> data, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    }
}
