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

            return (ReadMappedBacking(source, sourceBytes, MaximumTransferSnapshotViews, MaximumTransferSnapshotRuns),
                ReadMappedBacking(destination, destinationBytes, MaximumTransferSnapshotViews,
                    MaximumTransferSnapshotRuns));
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
        ulong size, int maximumViews, int maximumRuns = MaximumBackingSnapshotRuns)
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

            if (!IsCurrentWritableView(address, entry.Key, length))
            {
                return (default, "host-view-validation-failed");
            }

            var sectionIds = _backingTraceSectionIds ??= new ConditionalWeakTable<SafeFileHandle, StrongBox<ulong>>();
            var sectionId = sectionIds.GetValue(view.Slice.Section,
                static _ => new StrongBox<ulong>(++_nextBackingTraceSectionId)).Value;
            var sectionOffset = view.Slice.Index * PageSize + viewOffset;

            if (!AppendMappedBackingRun(runs, ref runCount, sectionId, sectionOffset, length))
            {
                return (default, "run-limit");
            }

            address += length;
        }

        return (ImmutableArray.Create(runs[..runCount]), "complete");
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

    private static bool IsCurrentWritableView(ulong address, ulong viewBase, ulong size)
    {
        if (VirtualQueryBacking((nuint)address, out var region, (nuint)sizeof(XMemMemoryInformation)) !=
            (nuint)sizeof(XMemMemoryInformation) || region.State != MemCommit || region.Type != MappedMemoryType ||
            region.Protection != PageReadWrite || region.AllocationBase != viewBase || region.BaseAddress > address)
        {
            return false;
        }

        var offset = address - region.BaseAddress;

        return offset < region.RegionSize && size <= region.RegionSize - offset;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "VirtualQuery")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nuint VirtualQueryBacking(nuint address, out XMemMemoryInformation region, nuint bytes);
}
