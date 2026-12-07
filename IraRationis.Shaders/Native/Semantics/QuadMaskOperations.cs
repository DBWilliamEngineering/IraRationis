namespace IraRationis.Shaders.Native.Semantics;

/// <summary>Fixed-width whole-quad bit expansion, independent of wave execution state.</summary>
internal static class QuadMaskOperations
{
    internal const int QuadWidth = 4;

    internal const int AdjacentBitShift = 1;

    internal const int AdjacentPairShift = QuadWidth / 2;

    internal const int Wave32LaneCount = IntegerWord32.BitWidth;

    internal const int Wave64LaneCount = Wave32LaneCount * 2;

    internal const uint QuadBits = (1U << QuadWidth) - 1U;

    internal const uint QuadLowBits32 = uint.MaxValue / QuadBits;

    internal const ulong QuadLowBits64 = ulong.MaxValue / QuadBits;

    internal const ulong EmptyMask = 0UL;

    internal static uint Expand(
        uint mask)
    {
        var folded = mask | (mask >> AdjacentBitShift);
        var occupied = (folded | (folded >> AdjacentPairShift)) & QuadLowBits32;

        return occupied * QuadBits;
    }

    internal static ulong Expand(
        ulong mask)
    {
        var folded = mask | (mask >> AdjacentBitShift);
        var occupied = (folded | (folded >> AdjacentPairShift)) & QuadLowBits64;

        return occupied * QuadBits;
    }
}
