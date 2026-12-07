using System.Buffers.Binary;

namespace IraRationis.Shaders.Native.Semantics;

/// <summary>Fixed-width integer primitives shared by the CPU semantics and shader lowering.</summary>
internal static class IntegerWord32
{
    private const int BitsPerByte = 8;

    private const int SingleBitGroupWidth = 1;

    private const int BitPairGroupWidth = 2;

    private const int NibbleGroupWidth = 4;

    private const uint AlternatingBitMask = 0x55555555U;

    private const uint AlternatingBitPairMask = 0x33333333U;

    private const uint AlternatingNibbleMask = 0x0F0F0F0FU;

    internal const int BitWidth = sizeof(uint) * BitsPerByte;

    internal const int ShiftCountMask = BitWidth - 1;

    internal const uint Zero = 0U;

    internal const uint LowBit = 1U;

    /// <summary>Reverse all bits, not merely the byte order, of a 32-bit word.</summary>
    internal static uint ReverseBits(
        uint value)
    {
        value = SwapAdjacentGroups(
            value: value,
            mask: AlternatingBitMask,
            width: SingleBitGroupWidth);

        value = SwapAdjacentGroups(
            value: value,
            mask: AlternatingBitPairMask,
            width: BitPairGroupWidth);

        value = SwapAdjacentGroups(
            value: value,
            mask: AlternatingNibbleMask,
            width: NibbleGroupWidth);

        return BinaryPrimitives.ReverseEndianness(value: value);
    }

    internal static uint ExtractUnsigned(
        uint value,
        uint offset,
        uint width)
    {
        // VALU BFE_U32 masks both controls to the low five bits.
        var bitOffset = (int)(offset & ShiftCountMask);
        var bitWidth = (int)(width & ShiftCountMask);

        return (value >> bitOffset) & ((LowBit << bitWidth) - LowBit);
    }

    internal static uint Median(
        uint first,
        uint second,
        uint third)
    {
        return Math.Max(
            val1: Math.Min(
                val1: first,
                val2: second),
            val2: Math.Min(
                val1: Math.Max(
                    val1: first,
                    val2: second),
                val2: third));
    }

    internal static int Median(
        int first,
        int second,
        int third)
    {
        return Math.Max(
            val1: Math.Min(
                val1: first,
                val2: second),
            val2: Math.Min(
                val1: Math.Max(
                    val1: first,
                    val2: second),
                val2: third));
    }

    private static uint SwapAdjacentGroups(
        uint value,
        uint mask,
        int width)
    {
        return ((value >> width) & mask) | ((value & mask) << width);
    }
}
