// /*
//  * @file MeshletBuffer.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Mesh\MeshletBuffer.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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

    public static bool TryGetGroupCount(
        ReadOnlySpan<byte> data,
        out int groups)
    {
        groups = 0;

        if (data.Length < HeaderBytes)
        {
            return false;
        }

        var count = (int)(ReadWord(
                data: data,
                offset: 0)
            & CountMask);

        if (count == 0 || HeaderBytes + (long)count * RecordBytes > data.Length)
        {
            return false;
        }

        groups = count;

        return true;
    }

    public static bool TryGetRange(
        ReadOnlySpan<byte> data,
        int group,
        out MeshletRange range)
    {
        range = default(MeshletRange);

        if (!TryGetGroupCount(
                data: data,
                groups: out var groups)
            || (uint)group >= (uint)groups)
        {
            return false;
        }

        return TryGetRangeCore(
            data: data,
            group: group,
            groups: groups,
            storageLength: data.Length,
            range: out range);
    }

    // Header/record inspection only. The claimed storage extent is checked but
    // never used to access bytes outside the supplied span.
    public static bool TryGetRequiredExtent(
        ReadOnlySpan<byte> data,
        int storageLength,
        out int requiredBytes)
    {
        requiredBytes = 0;

        if (storageLength < data.Length
            || !TryGetGroupCount(
                data: data,
                groups: out var groups))
        {
            return false;
        }

        var required = HeaderBytes + groups * RecordBytes;

        for (var group = 0; group < groups; group++)
        {
            if (!TryGetRangeCore(
                    data: data,
                    group: group,
                    groups: groups,
                    storageLength: storageLength,
                    range: out var range))
            {
                return false;
            }

            required = Math.Max(
                val1: required,
                val2: range.PrimitiveOffset + range.PrimitiveCount * sizeof(uint));

            required = Math.Max(
                val1: required,
                val2: range.VertexReferenceOffset + range.VertexCount * sizeof(ushort));
        }

        requiredBytes = required;

        return true;
    }

    private static bool TryGetRangeCore(
        ReadOnlySpan<byte> data,
        int group,
        int groups,
        int storageLength,
        out MeshletRange range)
    {
        range = default(MeshletRange);
        var recordOffset = HeaderBytes + group * RecordBytes;

        var first = ReadWord(
            data: data,
            offset: recordOffset);

        var second = ReadWord(
            data: data,
            offset: recordOffset + sizeof(uint));

        var vertices = (int)(first & 127U) + 1;
        var primitives = (int)((first >> 7) & 127U) + 1;

        // The shader combines overflow bits from the first word with the
        // two 16-bit stream indices from the second word.
        var streamBase = HeaderBytes + (long)groups * RecordBytes;
        var primitiveIndex = ((first << 1) & 0x10000U) | (second >> 16);
        var referenceIndex = ((first << 2) & 0x10000U) | (second & 0xFFFFU);

        var primitiveBytes = (long)ReadWord(
                data: data,
                offset: 4)
            * sizeof(uint);

        var referenceBase = streamBase + primitiveBytes;
        var primitiveOffset = streamBase + (long)primitiveIndex * sizeof(uint);
        var referenceOffset = referenceBase + (long)referenceIndex * sizeof(ushort);

        // Reject noncanonical or truncated streams instead of reproducing
        // the hardware's unchecked address arithmetic or fallback group 0.
        if (referenceBase > storageLength
            || primitiveOffset + (long)primitives * sizeof(uint) > referenceBase
            || referenceOffset + (long)vertices * sizeof(ushort) > storageLength)
        {
            return false;
        }

        range = new MeshletRange(
            VertexCount: vertices,
            PrimitiveCount: primitives,
            VertexReferenceOffset: (int)referenceOffset,
            PrimitiveOffset: (int)primitiveOffset);

        return true;
    }

    public static bool TrySummarize(
        ReadOnlySpan<byte> data,
        out MeshletStatistics statistics)
    {
        statistics = default(MeshletStatistics);

        if (!TryGetGroupCount(
                data: data,
                groups: out var groups))
        {
            return false;
        }

        var vertexReferences = 0;
        var primitives = 0;
        var culled = 0;
        uint maximumReference = 0;

        for (var group = 0; group < groups; group++)
        {
            if (!TryGetRangeCore(
                    data: data,
                    group: group,
                    groups: groups,
                    storageLength: data.Length,
                    range: out var range))
            {
                return false;
            }

            vertexReferences += range.VertexCount;
            primitives += range.PrimitiveCount;

            for (var index = 0; index < range.VertexCount; index++)
            {
                var offset = range.VertexReferenceOffset + index * sizeof(ushort);
                var reference = BinaryPrimitives.ReadUInt16LittleEndian(source: data[offset..]);

                maximumReference = Math.Max(
                    val1: maximumReference,
                    val2: reference);
            }

            for (var index = 0; index < range.PrimitiveCount; index++)
            {
                var packed = ReadWord(
                    data: data,
                    offset: range.PrimitiveOffset + index * sizeof(uint));

                // Invalid local corners are exported with the native cull bit.
                // Count rather than reject those primitives.
                if (!MeshPrimitivePacking.TryDecodeTriangle(
                        packed: packed,
                        vertexCount: range.VertexCount,
                        triangle: out var _))
                {
                    culled++;
                }
            }
        }

        statistics = new MeshletStatistics(
            Groups: groups,
            VertexReferences: vertexReferences,
            Primitives: primitives,
            CulledPrimitives: culled,
            MaximumVertexReference: maximumReference);

        return true;
    }

    public static bool TryGetMaximumVertexReference(
        ReadOnlySpan<byte> data,
        int expectedGroups,
        out uint maximum)
    {
        maximum = 0;

        if (!TryGetGroupCount(
                data: data,
                groups: out var groups)
            || groups != expectedGroups)
        {
            return false;
        }

        for (var group = 0; group < groups; group++)
        {
            if (!TryGetRangeCore(
                    data: data,
                    group: group,
                    groups: groups,
                    storageLength: data.Length,
                    range: out var range))
            {
                return false;
            }

            var references = data.Slice(
                start: range.VertexReferenceOffset,
                length: range.VertexCount * sizeof(ushort));

            for (var offset = 0; offset < references.Length; offset += sizeof(ushort))
            {
                maximum = Math.Max(
                    val1: maximum,
                    val2: BinaryPrimitives.ReadUInt16LittleEndian(source: references[offset..]));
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

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: data,
            value: 0x80000001U);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: data[4..],
            value: 1);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: data[12..],
            value: 2);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: data[28..],
            value: (1U << 7) | (2U << 14));

        BinaryPrimitives.WriteUInt16LittleEndian(
            destination: data[32..],
            value: 7);

        BinaryPrimitives.WriteUInt16LittleEndian(
            destination: data[34..],
            value: 9);

        BinaryPrimitives.WriteUInt16LittleEndian(
            destination: data[36..],
            value: 11);

        if (!TryGetRange(
                data: data,
                group: 0,
                range: out var range)
            || range
            != new MeshletRange(
                VertexCount: 3,
                PrimitiveCount: 1,
                VertexReferenceOffset: 32,
                PrimitiveOffset: 28)
            || !TryGetMaximumVertexReference(
                data: data,
                expectedGroups: 1,
                maximum: out var maximum)
            || maximum != 11
            || TryGetMaximumVertexReference(
                data: data,
                expectedGroups: 2,
                maximum: out var _)
            || TryGetMaximumVertexReference(
                data: data[..^1],
                expectedGroups: 1,
                maximum: out var _)
            || !TrySummarize(
                data: data,
                statistics: out var statistics)
            || statistics
            != new MeshletStatistics(
                Groups: 1,
                VertexReferences: 3,
                Primitives: 1,
                CulledPrimitives: 0,
                MaximumVertexReference: 11)
            || TryGetRange(
                data: data,
                group: 1,
                range: out var _)
            || TrySummarize(
                data: data[..^1],
                statistics: out var _))
        {
            throw new InvalidOperationException(message: "Meshlet buffer layout contract failed.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: data[28..],
            value: 3);

        if (!TrySummarize(
                data: data,
                statistics: out var culled)
            || culled.CulledPrimitives != 1)
        {
            throw new InvalidOperationException(message: "Meshlet primitive culling contract failed.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: data[4..],
            value: uint.MaxValue);

        if (TrySummarize(
                data: data,
                statistics: out var _))
        {
            throw new InvalidOperationException(message: "Meshlet stream bounds contract failed.");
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

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: data,
            value: 0x80000000U | groups);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: data.AsSpan(start: 4),
            value: elementCount);

        for (var group = 0; group < groups; group++)
        {
            var first = group * elementsPerGroup;

            var record = data.AsSpan(
                start: HeaderBytes + group * RecordBytes,
                length: RecordBytes);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: record,
                value: 127U | (127U << 7));

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: record[4..],
                value: ((uint)first << 16) | (uint)first);
        }

        for (var index = 0; index < elementCount; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: data.AsSpan(start: primitiveBase + index * sizeof(uint)),
                value: (1U << 7) | (2U << 14));

            BinaryPrimitives.WriteUInt16LittleEndian(
                destination: data.AsSpan(start: referenceBase + index * sizeof(ushort)),
                value: (ushort)index);
        }

        if (!TryGetRequiredExtent(
                data: data.AsSpan(
                    start: 0,
                    length: 64 * 1024),
                storageLength: bytes,
                requiredBytes: out var required)
            || required != bytes
            || TryGetRequiredExtent(
                data: data.AsSpan(
                    start: 0,
                    length: primitiveBase),
                storageLength: bytes - 1,
                requiredBytes: out var _)
            || TryGetRequiredExtent(
                data: data.AsSpan(
                    start: 0,
                    length: primitiveBase - 1),
                storageLength: bytes,
                requiredBytes: out var _)
            || TryGetMaximumVertexReference(
                data: data.AsSpan(
                    start: 0,
                    length: 64 * 1024),
                expectedGroups: groups,
                maximum: out var _)
            || !TryGetMaximumVertexReference(
                data: data,
                expectedGroups: groups,
                maximum: out var maximum)
            || maximum != elementCount - 1
            || !TrySummarize(
                data: data,
                statistics: out var statistics)
            || statistics.Groups != groups
            || statistics.VertexReferences != elementCount
            || statistics.Primitives != elementCount)
        {
            throw new InvalidOperationException(message: "Large meshlet stream extent or truncation contract failed.");
        }
    }

    private static uint ReadWord(
        ReadOnlySpan<byte> data,
        int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(source: data[offset..]);
    }
}
