/*
 * @file NativeBufferStorePlan.cs
 * @description Describes a verified constant buffer store or a count-guarded typed fill.
 * @author Damon William
 * @date 2026-12-04
 */

using IraRationis.Shaders.Native.Models;

namespace IraRationis.Shaders.Compute.Models;

public readonly record struct NativeBufferStorePlan(
    NativeResourceBinding Output,
    bool Indexed,
    bool Typed,
    int WordsPerStore,
    uint First,
    uint Second,
    uint Third,
    uint Fourth)
{
    public const byte CountRootSlot = 1;
    public const uint IndexedGroupWidth = 64;
    public const uint MaximumDispatchGroups = 65535;

    // Indexed typed fills use a count guard. Raw strided stores instead use the inline scalar as a byte stride.
    public bool Strided
    {
        get;
        init;
    }

    public bool TryGetWriteWords(uint groupsX, uint groupsY, uint groupsZ, uint elementCount,
        int viewWords, out int writeWords)
    {
        writeWords = 0;

        if (groupsX > MaximumDispatchGroups || groupsY != 1 || groupsZ != 1 ||
            (!Indexed && groupsX > 1) || viewWords < WordsPerStore)
        {
            return false;
        }

        if (groupsX == 0)
        {
            return true;
        }

        if (Strided)
        {
            if (!Indexed || Typed || WordsPerStore is < 1 or > 4 || (elementCount & (sizeof(uint) - 1)) != 0 ||
                elementCount < (uint)WordsPerStore * sizeof(uint))
            {
                return false;
            }

            // Reject wraparound, overlapping stores and any out-of-view lane before the first write.
            var lanes = (ulong)groupsX * IndexedGroupWidth;
            var extent = (lanes - 1) * elementCount + (uint)WordsPerStore * sizeof(uint);

            if (extent > uint.MaxValue || extent > (ulong)viewWords * sizeof(uint))
            {
                return false;
            }

            writeWords = (int)(extent / sizeof(uint));

            return true;
        }

        var words = Indexed ? Math.Min(groupsX * IndexedGroupWidth, elementCount) : (uint)WordsPerStore;

        if (words > viewWords)
        {
            return false;
        }

        writeWords = (int)words;

        return true;
    }
}
