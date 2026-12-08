// /*
//  * @file NativeBufferStorePlan.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Models\NativeBufferStorePlan.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file NativeBufferStorePlan.cs
 * @description Describes a verified constant buffer store or a count-guarded typed fill.
 * @author Damon William
 * @date 2026-12-04
 */

using System.Collections.Immutable;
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

    private const int MaximumScalarWriteOffsets = 16;

    private const uint MaximumScalarOffset = 4092;

    public bool RelocatedScalarTable
    {
        get;

        init;
    }

    public ImmutableArray<uint> ScalarStoreOffsets
    {
        get;

        init;
    }

    public ImmutableArray<NativeScalarStore> ScalarStores
    {
        get;

        init;
    }

    // Indexed typed fills use a count guard. Raw strided stores instead use the inline scalar as a byte stride.
    public bool Strided
    {
        get;

        init;
    }

    // A descriptor-indexed structured store has a fixed, proved thread-group width
    // and uses the native descriptor stride, not a guest inline count/stride argument.
    public uint FixedIndexedGroupWidth
    {
        get;
        init;
    }

    // Per-record effects proven from the structured MUBUF instruction sequence.
    // A scalar invocation addresses record zero; indexed invocations use the fixed ABI.
    public ImmutableArray<NativeScalarStore> RecordStores
    {
        get;
        init;
    }

    public bool TryGetRecordExtent(out uint end)
    {
        end = 0;
        if (RecordStores.IsDefaultOrEmpty || RecordStores.Length > NativeScalarStore.MaximumStores
            || Typed || RelocatedScalarTable || !ScalarStores.IsDefaultOrEmpty || !ScalarStoreOffsets.IsDefaultOrEmpty
            || Output.ShapeOrStride is < sizeof(uint) or > 2048 || Output.ShapeOrStride % sizeof(uint) != 0
            || Indexed != Strided || Indexed != (FixedIndexedGroupWidth != 0)
            || (Indexed && (FixedIndexedGroupWidth is 0 or > 1024
                || !System.Numerics.BitOperations.IsPow2(FixedIndexedGroupWidth)))
            || RecordStores[0] != new NativeScalarStore(ByteOffset, WordsPerStore, First, Second, Third, Fourth))
        {
            return false;
        }
        foreach (var store in RecordStores)
        {
            if (store.Offset < end || !store.TryGetEnd(out end) || end > Output.ShapeOrStride)
            {
                return false;
            }
        }
        return true;
    }

    public uint StoreGroupWidth
    {
        get
        {
            return FixedIndexedGroupWidth == 0 ? IndexedGroupWidth : FixedIndexedGroupWidth;
        }
    }

    // Fixed displacement for a single unformatted store. The extent includes the offset;
    // publication writes only WordsPerStore at this displacement.
    public uint ByteOffset
    {
        get;

        init;
    }

    public bool TryGetWriteWords(
        uint groupsX,
        uint groupsY,
        uint groupsZ,
        uint elementCount,
        int viewWords,
        out int writeWords)
    {
        writeWords = 0;

        if (groupsX > MaximumDispatchGroups
            || groupsY != 1
            || groupsZ != 1
            || (!Indexed && groupsX > 1)
            || WordsPerStore is < 1 or > 4
            || viewWords < WordsPerStore
            || ByteOffset > 4092
            || (ByteOffset & (sizeof(uint) - 1)) != 0
            || (RecordStores.IsDefault && ByteOffset != 0 && (Indexed || Typed || Strided)))
        {
            return false;
        }

        if (!RecordStores.IsDefault)
        {
            if (!TryGetRecordExtent(out var recordEnd)
                || elementCount != (Indexed ? Output.ShapeOrStride : 0U))
            {
                return false;
            }
            if (groupsX == 0)
            {
                return true;
            }
            var records = Indexed ? (ulong)groupsX * StoreGroupWidth : 1UL;
            var extent = (records - 1) * Output.ShapeOrStride + recordEnd;
            if (extent > uint.MaxValue || extent > (ulong)viewWords * sizeof(uint))
            {
                return false;
            }
            writeWords = (int)(extent / sizeof(uint));
            return true;
        }

        if (FixedIndexedGroupWidth != 0)
        {
            if (FixedIndexedGroupWidth is not (32 or 64)
                || !Indexed || !Strided || Typed || RelocatedScalarTable
                || !ScalarStores.IsDefaultOrEmpty || !ScalarStoreOffsets.IsDefaultOrEmpty
                || Output.ShapeOrStride is < sizeof(uint) or > 2048
                || Output.ShapeOrStride % sizeof(uint) != 0
                || elementCount != Output.ShapeOrStride
                || elementCount < (uint)WordsPerStore * sizeof(uint))
            {
                return false;
            }
        }

        if (!ScalarStores.IsDefault)
        {
            if (!RelocatedScalarTable
                || Indexed
                || Typed
                || Strided
                || Output.ShapeOrStride != 1
                || !NativeScalarStore.TryGetSequenceExtent(
                    stores: ScalarStores.AsSpan(),
                    offsets: ScalarStoreOffsets.AsSpan(),
                    end: out var sequenceEnd)
                || ScalarStores[0] != new NativeScalarStore(
                    ByteOffset, WordsPerStore, First, Second, Third, Fourth)
                || sequenceEnd / sizeof(uint) > viewWords)
            {
                return false;
            }

            writeWords = groupsX == 0 ? 0 : (int)(sequenceEnd / sizeof(uint));

            return true;
        }

        if (groupsX == 0)
        {
            return true;
        }

        if (Strided)
        {
            if (!Indexed
                || Typed
                || WordsPerStore is < 1 or > 4
                || (elementCount & (sizeof(uint) - 1)) != 0
                || elementCount < (uint)WordsPerStore * sizeof(uint))
            {
                return false;
            }

            // Reject wraparound, overlapping stores and any out-of-view lane before the first write.
            var lanes = (ulong)groupsX * StoreGroupWidth;
            var extent = (lanes - 1) * elementCount + (uint)WordsPerStore * sizeof(uint);

            if (extent > uint.MaxValue || extent > (ulong)viewWords * sizeof(uint))
            {
                return false;
            }

            writeWords = (int)(extent / sizeof(uint));

            return true;
        }

        var maximumOffset = ByteOffset;

        if (RelocatedScalarTable)
        {
            if (Indexed
                || Typed
                || Strided
                || ScalarStoreOffsets.IsDefaultOrEmpty
                || ScalarStoreOffsets.Length > MaximumScalarWriteOffsets
                || ScalarStoreOffsets[index: 0] != ByteOffset)
            {
                return false;
            }

            var end = 0U;

            foreach (var offset in ScalarStoreOffsets)
            {
                if (offset < end || offset > MaximumScalarOffset || offset % sizeof(uint) != 0)
                {
                    return false;
                }

                maximumOffset = offset;
                end = offset + (uint)WordsPerStore * sizeof(uint);
            }
        }
        else if (!ScalarStoreOffsets.IsDefaultOrEmpty)
        {
            return false;
        }

        var words = Indexed
            ? Math.Min(
                val1: groupsX * IndexedGroupWidth,
                val2: elementCount)
            : (uint)WordsPerStore + maximumOffset / sizeof(uint);

        if (words > viewWords)
        {
            return false;
        }

        writeWords = (int)words;

        return true;
    }
}
