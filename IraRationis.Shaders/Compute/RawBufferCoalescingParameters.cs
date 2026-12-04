/*
 * @file RawBufferCoalescingParameters.cs
 * @description Reads the live constant fields used by the native raw-buffer coalescing dispatch.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Buffers.Binary;

namespace IraRationis.Shaders.Compute;

public readonly record struct RawBufferCoalescingParameters(
    int SizeShift,
    uint MergeSizeBias,
    uint HeaderBytes,
    uint BinOrigin,
    int BinCount,
    uint BinBytes)
{
    public const int ConstantBytes = 48;
    public const int MaximumBins = 1024;

    public static bool TryRead(ReadOnlySpan<byte> constants, out RawBufferCoalescingParameters parameters)
    {
        parameters = default;

        if (constants.Length != ConstantBytes)
        {
            return false;
        }

        var shift = (int)(BinaryPrimitives.ReadUInt32LittleEndian(constants[12..]) & 31);
        var mergeSizeBias = BinaryPrimitives.ReadUInt32LittleEndian(constants[16..]);
        var headerBytes = BinaryPrimitives.ReadUInt32LittleEndian(constants[20..]);
        var binOrigin = BinaryPrimitives.ReadUInt32LittleEndian(constants[24..]);
        var binCount = BinaryPrimitives.ReadUInt32LittleEndian(constants[36..]);
        var binBytes = BinaryPrimitives.ReadUInt32LittleEndian(constants[40..]);

        if (binCount is 0 or > MaximumBins || binBytes == 0 || headerBytes < sizeof(uint) ||
            (headerBytes & (sizeof(uint) - 1)) != 0)
        {
            return false;
        }

        parameters = new RawBufferCoalescingParameters(shift, mergeSizeBias, headerBytes, binOrigin,
            (int)binCount, binBytes);

        return true;
    }
}
