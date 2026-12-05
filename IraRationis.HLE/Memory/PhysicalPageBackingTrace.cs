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

    public static ImmutableArray<MappedBackingRun> CaptureMappedBacking(ulong address, ulong size)
    {
        return CaptureMappedBacking(address, size, MaximumBackingSnapshotViews).Runs;
    }

    public static (ImmutableArray<MappedBackingRun> Runs, string Status) DescribeMappedBacking(ulong address,
        ulong size)
    {
        return CaptureMappedBacking(address, size, MaximumFailureSnapshotViews);
    }

    // Source and destination must be sampled in the same view-index transaction.
    // A trace snapshot is intentionally best-effort; an execution snapshot has a bounded wait.
    public static ((ImmutableArray<MappedBackingRun> Runs, string Status) Source,
        (ImmutableArray<MappedBackingRun> Runs, string Status) Destination) DescribeMappedBackingPair(
            ulong source, ulong sourceBytes, ulong destination, ulong destinationBytes)
    {
        return DescribeBackingPairCore(source, sourceBytes, destination, destinationBytes, false);
    }

    // Transfer destinations can be ordinary private allocations or reservations which
    // become backed before ordered execution. These are not physical section identities.
    public static ((ImmutableArray<MappedBackingRun> Runs, string Status) Source,
        (ImmutableArray<MappedBackingRun> Runs, string Status) Destination) DescribeTransferBackingPair(
            ulong source, ulong sourceBytes, ulong destination, ulong destinationBytes)
    {
        return DescribeBackingPairCore(source, sourceBytes, destination, destinationBytes, true);
    }

    private static ((ImmutableArray<MappedBackingRun> Runs, string Status) Source,
        (ImmutableArray<MappedBackingRun> Runs, string Status) Destination) DescribeBackingPairCore(
            ulong source, ulong sourceBytes, ulong destination, ulong destinationBytes, bool classifyDestination)
    {
        if (!IsBackingRangeValid(source, sourceBytes) || !IsBackingRangeValid(destination, destinationBytes))
        {
            return ((default, "invalid-range"), (default, "invalid-range"));
        }

        var lastError = Marshal.GetLastSystemError();
        var entered = false;

        try
        {
            Monitor.TryEnter(ViewGate, TransferSnapshotWaitMilliseconds, ref entered);

            if (!entered)
            {
                return ((default, "view-table-timeout"), (default, "view-table-timeout"));
            }

            var from = ReadMappedBacking(source, sourceBytes, MaximumTransferSnapshotViews,
                MaximumTransferSnapshotRuns);
            var to = ReadMappedBacking(destination, destinationBytes, MaximumTransferSnapshotViews,
                MaximumTransferSnapshotRuns);

            if (classifyDestination && from.Status == "missing-tracked-view")
            {
                from = ReadUnmappedTransferDestination(source, sourceBytes);
            }

            if (classifyDestination && to.Status == "missing-tracked-view")
            {
                to = ReadUnmappedTransferDestination(destination, destinationBytes);
            }

            return (from, to);
        }
        catch (OutOfMemoryException)
        {
            return ((default, "snapshot-allocation-failed"), (default, "snapshot-allocation-failed"));
        }
        finally
        {
            if (entered)
            {
                Monitor.Exit(ViewGate);
            }

            Marshal.SetLastSystemError(lastError);
        }
    }

    // A private result encodes allocation base, allocation-relative offset and length.
    // Never compare its first field to a physical section ID. The kind is mandatory.
    // VirtualQuery is a point-in-time check, not an allocation lifetime lease.
    private static (ImmutableArray<MappedBackingRun> Runs, string Status) ReadUnmappedTransferDestination(
        ulong address, ulong size, bool requireWritable = true)
    {
        Debug.Assert(Monitor.IsEntered(ViewGate));

        if (Views.SnapshotOverlaps(address, size).Length != 0)
        {
            return (default, "incomplete-tracked-destination");
        }

        var start = address;
        var end = address + size;
        ulong allocation = 0;
        string? kind = null;

        for (var count = 0; address < end; count++)
        {
            if (count >= MaximumTransferSnapshotViews)
            {
                return (default, "private-region-limit");
            }

            if (VirtualQueryBacking((nuint)address, out var region, (nuint)sizeof(XMemMemoryInformation)) !=
                (nuint)sizeof(XMemMemoryInformation))
            {
                return (default, $"destination-query-failed: address=0x{address:X}");
            }

            var regionBase = (ulong)region.BaseAddress;
            var allocationBase = (ulong)region.AllocationBase;
            var regionBytes = (ulong)region.RegionSize;
            var currentKind = region.State == MemCommit && region.Type == PrivateMemoryType &&
                              (region.Protection == PageReadWrite ||
                               (!requireWritable && region.Protection == PageReadOnly))
                ? CommittedPrivateBackingStatus
                : region.State == ReservedMemoryState && region.Type is 0 or PrivateMemoryType
                    ? "reserved-destination"
                    : null;

            if (currentKind == null || allocationBase == 0 || allocationBase > start ||
                regionBase > address || address - regionBase >= regionBytes ||
                (kind != null && (kind != currentKind || allocation != allocationBase)))
            {
                return (default, $"destination-unavailable: address=0x{address:X}; state=0x{region.State:X}; " +
                                 $"type=0x{region.Type:X}; protection=0x{region.Protection:X}; " +
                                 $"allocation=0x{allocationBase:X}; region=0x{regionBase:X}+0x{regionBytes:X}");
            }

            allocation = allocationBase;
            kind = currentKind;
            var advance = Math.Min(regionBytes - (address - regionBase), end - address);
            address += advance;
        }

        return ([(allocation, start - allocation, size)], kind!);
    }

    private static bool IsBackingRangeValid(ulong address, ulong size)
    {
        return address != 0 && address <= nuint.MaxValue && size != 0 &&
               size <= nuint.MaxValue - address;
    }

    private static (ImmutableArray<MappedBackingRun> Runs, string Status) CaptureMappedBacking(ulong address,
        ulong size, int maximumViews)
    {
        if (!IsBackingRangeValid(address, size))
        {
            return (default, "invalid-range");
        }

        var lastError = Marshal.GetLastSystemError();
        var entered = false;

        try
        {
            Monitor.TryEnter(ViewGate, ref entered);

            return entered ? ReadMappedBacking(address, size, maximumViews) : (default, "view-table-busy");
        }
        catch (OutOfMemoryException)
        {
            return (default, "snapshot-allocation-failed");
        }
        finally
        {
            if (entered)
            {
                Monitor.Exit(ViewGate);
            }

            Marshal.SetLastSystemError(lastError);
        }
    }

    private static (ImmutableArray<MappedBackingRun> Runs, string Status) ReadMappedBacking(ulong address,
        ulong size, int maximumViews, int maximumRuns = MaximumBackingSnapshotRuns, bool requireWritable = true)
    {
        Debug.Assert(Monitor.IsEntered(ViewGate));
        Span<MappedBackingRun> runs = stackalloc MappedBackingRun[maximumRuns];
        var runCount = 0;
        var end = address + size;

        // O(v log n) for v verified mapped views and n entries in Views.
        for (var viewsRead = 0; address < end; viewsRead++)
        {
            if (viewsRead >= maximumViews)
            {
                return (default, "view-limit");
            }

            if (!Views.TryGetContaining(address, out var entry))
            {
                return (default, "missing-tracked-view");
            }

            var view = entry.Value;
            var viewOffset = address - entry.Key;
            var length = Math.Min(view.Size - viewOffset, end - address);

            if (!IsCurrentMappedView(address, entry.Key, length, requireWritable))
            {
                return (default, "host-view-validation-failed");
            }

            var sectionId = GetBackingSectionIdentity(view.Slice.Section);
            var sectionOffset = view.Slice.Index * PageSize + viewOffset;

            if (!AppendMappedBackingRun(runs, ref runCount, sectionId, sectionOffset, length))
            {
                return (default, "run-limit");
            }

            address += length;
        }

        return (ImmutableArray.Create(runs[..runCount]), "complete");
    }

    private static ulong GetBackingSectionIdentity(SafeFileHandle section)
    {
        Debug.Assert(Monitor.IsEntered(ViewGate));
        var identities = _backingTraceSectionIds ??= new ConditionalWeakTable<SafeFileHandle, StrongBox<ulong>>();

        return identities.GetValue(section, static _ => new StrongBox<ulong>(++_nextBackingTraceSectionId)).Value;
    }

    private static bool AppendMappedBackingRun(Span<MappedBackingRun> runs, ref int count, ulong sectionId,
        ulong byteOffset, ulong byteLength)
    {
        if (count != 0)
        {
            ref var previous = ref runs[count - 1];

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

        runs[count++] = (sectionId, byteOffset, byteLength);

        return true;
    }

    private static bool IsCurrentMappedView(ulong address, ulong viewBase, ulong size, bool requireWritable)
    {
        var end = address + size;

        for (var regions = 0; address < end; regions++)
        {
            if (regions == MaximumTransferSnapshotViews ||
                VirtualQueryBacking((nuint)address, out var region, (nuint)sizeof(XMemMemoryInformation)) !=
                (nuint)sizeof(XMemMemoryInformation) || region.State != MemCommit || region.Type != MappedMemoryType ||
                (region.Protection != PageReadWrite && (requireWritable || region.Protection != PageReadOnly)) ||
                region.AllocationBase != viewBase || region.BaseAddress > address)
            {
                return false;
            }

            var offset = address - region.BaseAddress;

            if (offset >= region.RegionSize)
            {
                return false;
            }

            address += Math.Min(end - address, region.RegionSize - offset);
        }

        return true;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "VirtualQuery")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nuint VirtualQueryBacking(nuint address, out XMemMemoryInformation region, nuint bytes);
}
