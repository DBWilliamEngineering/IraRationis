/*
 * @file CachedPipelineDescriptorReader.cs
 * @description Decodes the guest pipeline cache creation ABI into validated payload ranges.
 * @author Damon William
 * @date 2026-11-28
 */

using System.Buffers.Binary;
using IraRationis.Graphics.Shaders.Models;

namespace IraRationis.Graphics.Shaders;

internal static class CachedPipelineDescriptorReader
{
    internal const int StateRangeIndex = 0;
    internal const int OutputRangeIndex = 1;
    internal const int ShaderRangeStart = 2;
    internal const int ShaderRangeStride = 2;
    internal const int MaximumRangeCount = ShaderRangeStart + 7 * ShaderRangeStride;

    private const int RangeBytes = 2 * sizeof(ulong);
    private const int MaximumRangeBytes = 16 * 1024 * 1024;

    internal static int RangeCount(bool graphics)
    {
        return graphics ? MaximumRangeCount : ShaderRangeStart + ShaderRangeStride;
    }

    internal static int DescriptorBytes(bool graphics)
    {
        return sizeof(ulong) + RangeCount(graphics) * RangeBytes;
    }

    internal static bool TryDecode(ReadOnlySpan<byte> descriptor, bool graphics, Span<CachedPipelineRange> ranges,
        out ulong root)
    {
        root = 0;
        var rangeCount = RangeCount(graphics);

        if (descriptor.Length != DescriptorBytes(graphics) || ranges.Length < rangeCount)
        {
            return false;
        }

        var rootAddress = BinaryPrimitives.ReadUInt64LittleEndian(descriptor);

        if (rootAddress > (ulong)nint.MaxValue)
        {
            return false;
        }

        // O(range count), with one compute stage or seven graphics slots.
        for (var index = 0; index < rangeCount; index++)
        {
            var offset = sizeof(ulong) + index * RangeBytes;
            var address = BinaryPrimitives.ReadUInt64LittleEndian(descriptor[offset..]);
            var bytes = BinaryPrimitives.ReadUInt64LittleEndian(descriptor[(offset + sizeof(ulong))..]);

            if ((address == 0) != (bytes == 0) || bytes > MaximumRangeBytes || address > (ulong)nint.MaxValue ||
                bytes > (ulong)nint.MaxValue - address)
            {
                return false;
            }

            ranges[index] = new CachedPipelineRange(address, (int)bytes);
        }

        root = rootAddress;

        return true;
    }
}
