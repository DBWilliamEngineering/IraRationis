// /*
//  * @file RawBufferCoalescingParameters.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\RawBufferCoalescingParameters.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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

    public static bool TryRead(
        ReadOnlySpan<byte> constants,
        out RawBufferCoalescingParameters parameters)
    {
        parameters = default(RawBufferCoalescingParameters);

        if (constants.Length != ConstantBytes)
        {
            return false;
        }

        var shift = (int)(BinaryPrimitives.ReadUInt32LittleEndian(source: constants[12..]) & 31);
        var mergeSizeBias = BinaryPrimitives.ReadUInt32LittleEndian(source: constants[16..]);
        var headerBytes = BinaryPrimitives.ReadUInt32LittleEndian(source: constants[20..]);
        var binOrigin = BinaryPrimitives.ReadUInt32LittleEndian(source: constants[24..]);
        var binCount = BinaryPrimitives.ReadUInt32LittleEndian(source: constants[36..]);
        var binBytes = BinaryPrimitives.ReadUInt32LittleEndian(source: constants[40..]);

        if (binCount is 0 or > MaximumBins
            || binBytes == 0
            || headerBytes < sizeof(uint)
            || (headerBytes & (sizeof(uint) - 1)) != 0)
        {
            return false;
        }

        parameters = new RawBufferCoalescingParameters(
            SizeShift: shift,
            MergeSizeBias: mergeSizeBias,
            HeaderBytes: headerBytes,
            BinOrigin: binOrigin,
            BinCount: (int)binCount,
            BinBytes: binBytes);

        return true;
    }
}
