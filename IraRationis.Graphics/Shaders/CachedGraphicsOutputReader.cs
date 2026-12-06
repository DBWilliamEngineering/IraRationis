// /*
//  * @file CachedGraphicsOutputReader.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Shaders\CachedGraphicsOutputReader.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file CachedGraphicsOutputReader.cs
 * @description Parses the bounded output and vertex input metadata of a cached graphics pipeline.
 * @author Damon William
 * @date 2026-11-28
 */

using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Text;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Shaders.Models;

namespace IraRationis.Graphics.Shaders;

public static class CachedGraphicsOutputReader
{
    private const int TargetFormatsOffset = 0x10;

    private const int SampleMaskOffset = 0x1C;

    private const int DepthFormatOffset = 0x24;

    private const int TargetCountOffset = 0x25;

    private const int TopologyOffset = 0x26;

    private const int SampleCountOffset = 0x28;

    private const int VertexTableSizeOffset = 0x38;

    private const int VertexTableOffset = 0x4C;

    private const int VertexFieldsBytes = 6 * sizeof(uint);

    private const int MaximumTargetCount = 8;

    private const int MaximumVertexElements = 32;

    private const int MaximumSemanticBytes = 256;

    private const int MetadataAlignment = 4;

    private const byte TopologyMask = 0x0F;

    private const byte TopologyModifiersMask = 0xF0;

    public static bool TryRead(
        ReadOnlySpan<byte> metadata,
        [NotNullWhen(returnValue: true)] out CachedGraphicsOutputLayout? layout)
    {
        layout = null;

        if (metadata.Length < VertexTableOffset + sizeof(uint))
        {
            return false;
        }

        var formats = metadata.Slice(
            start: TargetFormatsOffset,
            length: MaximumTargetCount);

        var targetCount = metadata[index: TargetCountOffset];
        var sampleCount = metadata[index: SampleCountOffset];

        var vertexTableBytes = ReadWord(
            data: metadata,
            offset: VertexTableSizeOffset);

        var availableBytes = metadata.Length - VertexTableOffset;

        if (targetCount > MaximumTargetCount
            || formats[targetCount..]
                .ContainsAnyExcept(value: (byte)0)
            || sampleCount == 0
            || !BitOperations.IsPow2(value: (uint)sampleCount)
            || vertexTableBytes < sizeof(uint)
            || vertexTableBytes > availableBytes)
        {
            return false;
        }

        var table = metadata.Slice(
            start: VertexTableOffset,
            length: (int)vertexTableBytes);

        var padding = metadata[(VertexTableOffset + table.Length)..];

        if (padding.Length >= MetadataAlignment
            || padding.ContainsAnyExcept(value: (byte)0)
            || !TryReadVertexInputs(
                table: table,
                inputs: out var inputs))
        {
            return false;
        }

        var topology = metadata[index: TopologyOffset];

        layout = new CachedGraphicsOutputLayout(
            renderTargets: formats[..targetCount]
                .ToArray(),
            depthFormat: metadata[index: DepthFormatOffset],
            topology: (byte)(topology & TopologyMask),
            topologyModifiers: (byte)(topology & TopologyModifiersMask),
            sampleMask: ReadWord(
                data: metadata,
                offset: SampleMaskOffset),
            sampleCount: sampleCount,
            vertexInputs: inputs);

        return true;
    }

    private static bool TryReadVertexInputs(
        ReadOnlySpan<byte> table,
        [NotNullWhen(returnValue: true)] out VertexInputElement[]? inputs)
    {
        inputs = null;

        var count = ReadWord(
            data: table,
            offset: 0);

        if (count > MaximumVertexElements)
        {
            return false;
        }

        var elements = new VertexInputElement[(int)count];
        var remaining = table[sizeof(uint)..];

        // O(element count plus total semantic bytes). Entries are packed without alignment between elements.
        for (var index = 0; index < elements.Length; index++)
        {
            if (remaining.Length < sizeof(uint) + VertexFieldsBytes)
            {
                return false;
            }

            var nameBytes = ReadWord(
                data: remaining,
                offset: 0);

            if (nameBytes is < 2 or > MaximumSemanticBytes
                || nameBytes > remaining.Length - sizeof(uint) - VertexFieldsBytes)
            {
                return false;
            }

            var name = remaining.Slice(
                start: sizeof(uint),
                length: (int)nameBytes);

            if (name[^1] != 0
                || name[..^1]
                    .ContainsAnyExceptInRange(
                        lowInclusive: (byte)'!',
                        highInclusive: (byte)'~'))
            {
                return false;
            }

            var fields = remaining[(sizeof(uint) + name.Length)..];

            elements[index] = new VertexInputElement(
                Name: Encoding.ASCII.GetString(bytes: name[..^1]),
                Index: ReadWord(
                    data: fields,
                    offset: 0),
                Format: ReadWord(
                    data: fields,
                    offset: 4),
                Slot: ReadWord(
                    data: fields,
                    offset: 8),
                Offset: ReadWord(
                    data: fields,
                    offset: 12),
                Class: ReadWord(
                    data: fields,
                    offset: 16),
                Step: ReadWord(
                    data: fields,
                    offset: 20));

            remaining = fields[VertexFieldsBytes..];
        }

        if (!remaining.IsEmpty)
        {
            return false;
        }

        inputs = elements;

        return true;
    }

    private static uint ReadWord(
        ReadOnlySpan<byte> data,
        int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(source: data[offset..]);
    }
}
