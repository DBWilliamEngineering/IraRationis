// /*
//  * @file PhysicalPageBackingTrace.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Memory\PhysicalPageBackingTrace.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file PhysicalPageBackingTrace.cs
 * @description Captures immutable identities for bytes in tracked physical page views.
 * @author Damon William
 * @date 2026-11-29
 */

using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.HLE.Memory.Models;
using Microsoft.Win32.SafeHandles;
using MappedBackingRun = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.HLE.Memory;

public static unsafe partial class PhysicalPageModule
{
    private const int MaximumBackingSnapshotRuns = 16;

    private const int MaximumBackingSnapshotViews = 64;

    private const int MaximumFailureSnapshotViews = 512;

    private const int MaximumTransferSnapshotViews = 4096;

    private const int MaximumTransferSnapshotRuns = 128;

    private const int TransferSnapshotWaitMilliseconds = 200;

    private const uint MappedMemoryType = 0x40000;

    private const uint PrivateMemoryType = 0x20000;

    private const uint ReservedMemoryState = 0x2000;

    private const uint PageReadOnly = 2;

    private const string CommittedPrivateBackingStatus = "private-committed";

    private static ConditionalWeakTable<SafeFileHandle, StrongBox<ulong>>? _backingTraceSectionIds;

    private static ulong _nextBackingTraceSectionId;

    public static ImmutableArray<MappedBackingRun> CaptureMappedBacking(
        ulong address,
        ulong size)
    {
        return CaptureMappedBacking(
                address: address,
                size: size,
                maximumViews: MaximumBackingSnapshotViews)
            .Runs;
    }

    public static (ImmutableArray<MappedBackingRun> Runs, string Status) DescribeMappedBacking(
        ulong address,
        ulong size)
    {
        return CaptureMappedBacking(
            address: address,
            size: size,
            maximumViews: MaximumFailureSnapshotViews);
    }

    // Source and destination must be sampled in the same view-index transaction.
    // A trace snapshot is intentionally best-effort; an execution snapshot has a bounded wait.
    public static ((ImmutableArray<MappedBackingRun> Runs, string Status) Source,
        (ImmutableArray<MappedBackingRun> Runs, string Status) Destination) DescribeMappedBackingPair(
            ulong source,
            ulong sourceBytes,
            ulong destination,
            ulong destinationBytes)
    {
        return DescribeBackingPairCore(
            source: source,
            sourceBytes: sourceBytes,
            destination: destination,
            destinationBytes: destinationBytes,
            classifyDestination: false);
    }

    // Transfer destinations can be ordinary private allocations or reservations which
    // become backed before ordered execution. These are not physical section identities.
    public static ((ImmutableArray<MappedBackingRun> Runs, string Status) Source,
        (ImmutableArray<MappedBackingRun> Runs, string Status) Destination) DescribeTransferBackingPair(
            ulong source,
            ulong sourceBytes,
            ulong destination,
            ulong destinationBytes)
    {
        return DescribeBackingPairCore(
            source: source,
            sourceBytes: sourceBytes,
            destination: destination,
            destinationBytes: destinationBytes,
            classifyDestination: true);
    }

    private static ((ImmutableArray<MappedBackingRun> Runs, string Status) Source,
        (ImmutableArray<MappedBackingRun> Runs, string Status) Destination) DescribeBackingPairCore(
            ulong source,
            ulong sourceBytes,
            ulong destination,
            ulong destinationBytes,
            bool classifyDestination)
    {
        if (!IsBackingRangeValid(
                address: source,
                size: sourceBytes)
            || !IsBackingRangeValid(
                address: destination,
                size: destinationBytes))
        {
            return ((default(ImmutableArray<MappedBackingRun>), "invalid-range"),
                (default(ImmutableArray<MappedBackingRun>), "invalid-range"));
        }

        var lastError = Marshal.GetLastSystemError();
        var entered = false;

        try
        {
            Monitor.TryEnter(
                obj: ViewGate,
                millisecondsTimeout: TransferSnapshotWaitMilliseconds,
                lockTaken: ref entered);

            if (!entered)
            {
                return ((default(ImmutableArray<MappedBackingRun>), "view-table-timeout"),
                    (default(ImmutableArray<MappedBackingRun>), "view-table-timeout"));
            }

            var from = ReadMappedBacking(
                address: source,
                size: sourceBytes,
                maximumViews: MaximumTransferSnapshotViews,
                maximumRuns: MaximumTransferSnapshotRuns);

            var to = ReadMappedBacking(
                address: destination,
                size: destinationBytes,
                maximumViews: MaximumTransferSnapshotViews,
                maximumRuns: MaximumTransferSnapshotRuns);

            if (classifyDestination && from.Status == "missing-tracked-view")
            {
                from = ReadUnmappedTransferDestination(
                    address: source,
                    size: sourceBytes);
            }

            if (classifyDestination && to.Status == "missing-tracked-view")
            {
                to = ReadUnmappedTransferDestination(
                    address: destination,
                    size: destinationBytes);
            }

            return (from, to);
        }
        catch (OutOfMemoryException)
        {
            return ((default(ImmutableArray<MappedBackingRun>), "snapshot-allocation-failed"),
                (default(ImmutableArray<MappedBackingRun>), "snapshot-allocation-failed"));
        }
        finally
        {
            if (entered)
            {
                Monitor.Exit(obj: ViewGate);
            }

            Marshal.SetLastSystemError(error: lastError);
        }
    }

    // A private result encodes allocation base, allocation-relative offset and length.
    // Never compare its first field to a physical section ID. The kind is mandatory.
    // VirtualQuery is a point-in-time check, not an allocation lifetime lease.
    private static (ImmutableArray<MappedBackingRun> Runs, string Status) ReadUnmappedTransferDestination(
        ulong address,
        ulong size,
        bool requireWritable = true)
    {
        Debug.Assert(condition: Monitor.IsEntered(obj: ViewGate));

        if (Views.SnapshotOverlaps(
                    address: address,
                    size: size)
                .Length
            != 0)
        {
            return (default(ImmutableArray<MappedBackingRun>), "incomplete-tracked-destination");
        }

        var start = address;
        var end = address + size;
        ulong allocation = 0;
        string? kind = null;

        for (var count = 0; address < end; count++)
        {
            if (count >= MaximumTransferSnapshotViews)
            {
                return (default(ImmutableArray<MappedBackingRun>), "private-region-limit");
            }

            if (VirtualQueryBacking(
                    address: (nuint)address,
                    region: out var region,
                    bytes: (nuint)sizeof(XMemMemoryInformation))
                != (nuint)sizeof(XMemMemoryInformation))
            {
                return (default(ImmutableArray<MappedBackingRun>), $"destination-query-failed: address=0x{address:X}");
            }

            var regionBase = (ulong)region.BaseAddress;
            var allocationBase = (ulong)region.AllocationBase;
            var regionBytes = (ulong)region.RegionSize;

            var currentKind = region.State == MemCommit
                && region.Type == PrivateMemoryType
                && (region.Protection == PageReadWrite || (!requireWritable && region.Protection == PageReadOnly))
                    ? CommittedPrivateBackingStatus
                    : region.State == ReservedMemoryState && region.Type is 0 or PrivateMemoryType
                        ? "reserved-destination"
                        : null;

            if (currentKind == null
                || allocationBase == 0
                || allocationBase > start
                || regionBase > address
                || address - regionBase >= regionBytes
                || (kind != null && (kind != currentKind || allocation != allocationBase)))
            {
                return (default(ImmutableArray<MappedBackingRun>),
                    $"destination-unavailable: address=0x{address:X}; state=0x{region.State:X}; "
                    + $"type=0x{region.Type:X}; protection=0x{region.Protection:X}; "
                    + $"allocation=0x{allocationBase:X}; region=0x{regionBase:X}+0x{regionBytes:X}");
            }

            allocation = allocationBase;
            kind = currentKind;

            var advance = Math.Min(
                val1: regionBytes - (address - regionBase),
                val2: end - address);

            address += advance;
        }

        return ([(allocation, start - allocation, size)], kind!);
    }

    private static bool IsBackingRangeValid(
        ulong address,
        ulong size)
    {
        return address != 0 && address <= nuint.MaxValue && size != 0 && size <= nuint.MaxValue - address;
    }

    private static (ImmutableArray<MappedBackingRun> Runs, string Status) CaptureMappedBacking(
        ulong address,
        ulong size,
        int maximumViews)
    {
        if (!IsBackingRangeValid(
                address: address,
                size: size))
        {
            return (default(ImmutableArray<MappedBackingRun>), "invalid-range");
        }

        var lastError = Marshal.GetLastSystemError();
        var entered = false;

        try
        {
            Monitor.TryEnter(
                obj: ViewGate,
                lockTaken: ref entered);

            return entered
                ? ReadMappedBacking(
                    address: address,
                    size: size,
                    maximumViews: maximumViews)
                : (default(ImmutableArray<MappedBackingRun>), "view-table-busy");
        }
        catch (OutOfMemoryException)
        {
            return (default(ImmutableArray<MappedBackingRun>), "snapshot-allocation-failed");
        }
        finally
        {
            if (entered)
            {
                Monitor.Exit(obj: ViewGate);
            }

            Marshal.SetLastSystemError(error: lastError);
        }
    }

    private static (ImmutableArray<MappedBackingRun> Runs, string Status) ReadMappedBacking(
        ulong address,
        ulong size,
        int maximumViews,
        int maximumRuns = MaximumBackingSnapshotRuns,
        bool requireWritable = true)
    {
        Debug.Assert(condition: Monitor.IsEntered(obj: ViewGate));
        Span<MappedBackingRun> runs = stackalloc MappedBackingRun[maximumRuns];
        var runCount = 0;
        var end = address + size;

        // O(v log n) for v verified mapped views and n entries in Views.
        for (var viewsRead = 0; address < end; viewsRead++)
        {
            if (viewsRead >= maximumViews)
            {
                return (default(ImmutableArray<MappedBackingRun>), "view-limit");
            }

            if (!Views.TryGetContaining(
                    address: address,
                    view: out var entry))
            {
                return (default(ImmutableArray<MappedBackingRun>), "missing-tracked-view");
            }

            var view = entry.Value;
            var viewOffset = address - entry.Key;

            var length = Math.Min(
                val1: view.Size - viewOffset,
                val2: end - address);

            if (!IsCurrentMappedView(
                    address: address,
                    viewBase: entry.Key,
                    size: length,
                    requireWritable: requireWritable))
            {
                return (default(ImmutableArray<MappedBackingRun>), "host-view-validation-failed");
            }

            var sectionId = GetBackingSectionIdentity(section: view.Slice.Section);
            var sectionOffset = view.Slice.Index * PageSize + viewOffset;

            if (!AppendMappedBackingRun(
                    runs: runs,
                    count: ref runCount,
                    sectionId: sectionId,
                    byteOffset: sectionOffset,
                    byteLength: length))
            {
                return (default(ImmutableArray<MappedBackingRun>), "run-limit");
            }

            address += length;
        }

        return (ImmutableArray.Create(items: runs[..runCount]), "complete");
    }

    private static ulong GetBackingSectionIdentity(
        SafeFileHandle section)
    {
        Debug.Assert(condition: Monitor.IsEntered(obj: ViewGate));
        var identities = _backingTraceSectionIds ??= new ConditionalWeakTable<SafeFileHandle, StrongBox<ulong>>();

        return identities.GetValue(
                key: section,
                createValueCallback: static _ => new StrongBox<ulong>(value: ++_nextBackingTraceSectionId))
            .Value;
    }

    private static bool AppendMappedBackingRun(
        Span<MappedBackingRun> runs,
        ref int count,
        ulong sectionId,
        ulong byteOffset,
        ulong byteLength)
    {
        if (count != 0)
        {
            ref var previous = ref runs[index: count - 1];

            if (previous.SectionId == sectionId && previous.ByteOffset + previous.ByteLength == byteOffset)
            {
                previous.ByteLength += byteLength;

                return true;
            }
        }

        if (count == runs.Length)
        {
            return false;
        }

        runs[index: count++] = (sectionId, byteOffset, byteLength);

        return true;
    }

    private static bool IsCurrentMappedView(
        ulong address,
        ulong viewBase,
        ulong size,
        bool requireWritable)
    {
        var end = address + size;

        for (var regions = 0; address < end; regions++)
        {
            if (regions == MaximumTransferSnapshotViews
                || VirtualQueryBacking(
                    address: (nuint)address,
                    region: out var region,
                    bytes: (nuint)sizeof(XMemMemoryInformation))
                != (nuint)sizeof(XMemMemoryInformation)
                || region.State != MemCommit
                || region.Type != MappedMemoryType
                || (region.Protection != PageReadWrite && (requireWritable || region.Protection != PageReadOnly))
                || region.AllocationBase != viewBase
                || region.BaseAddress > address)
            {
                return false;
            }

            var offset = address - region.BaseAddress;

            if (offset >= region.RegionSize)
            {
                return false;
            }

            address += Math.Min(
                val1: end - address,
                val2: region.RegionSize - offset);
        }

        return true;
    }

    [LibraryImport(
         libraryName: "kernel32.dll",
         EntryPoint = "VirtualQuery"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nuint VirtualQueryBacking(
        nuint address,
        out XMemMemoryInformation region,
        nuint bytes);
}
