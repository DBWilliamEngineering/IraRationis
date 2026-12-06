// /*
//  * @file PhysicalTextureSnapshots.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Memory\PhysicalTextureSnapshots.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file PhysicalTextureSnapshots.cs
 * @description Captures texture bytes under the tracked mapping lifecycle.
 * @author Damon William
 * @date 2026-12-04
 * @details GPU reservations follow live virtual allocations and preserve the physical ranges they occupied.
 */

using System.Collections.Immutable;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using Run = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.HLE.Memory;

public static partial class PhysicalPageModule
{
    private const int MaximumTextureGpuReservations = 65536;

    private const ulong MaximumTextureReservationBytes = 512UL << 20;

    private static readonly TextureGpuReservationIndex TextureGpuReservations =
        new(
            capacity: MaximumTextureGpuReservations,
            maximumReservationBytes: MaximumTextureReservationBytes);

    public static bool ReserveTextureGpuBacking(
        long generation,
        ulong address,
        ulong bytes)
    {
        lock (ViewGate)
        {
            try
            {
                if (!TextureGpuReservations.TryReserve(
                        generation: generation,
                        address: address,
                        bytes: bytes))
                {
                    return false;
                }

                var end = address + bytes;

                foreach (var entry in Views.SnapshotOverlaps(
                             address: address,
                             size: bytes))
                {
                    var start = Math.Max(
                        val1: address,
                        val2: entry.Key);

                    var stop = Math.Min(
                        val1: end,
                        val2: entry.Key + entry.Value.Size);

                    var section = GetBackingSectionIdentity(section: entry.Value.Slice.Section);
                    var offset = checked(entry.Value.Slice.Index * PageSize + (start - entry.Key));

                    if (!TextureGpuReservations.ObserveReservedBacking(
                            section: section,
                            offset: offset,
                            bytes: stop - start))
                    {
                        return false;
                    }
                }

                return true;
            }
            catch (Exception exception) when (exception is OutOfMemoryException or OverflowException)
            {
                TextureGpuReservations.MarkIncomplete();

                return false;
            }
        }
    }

    public static void RetireTextureGpuBacking(
        long generation)
    {
        lock (ViewGate)
        {
            TextureGpuReservations.Retire(generation: generation);
        }
    }

    public static MappedTextureSnapshotStatus CaptureSampledTextureBacking(
        ulong address,
        ulong bytes,
        ImmutableArray<Run> expected,
        bool allowUntracked,
        Func<bool> read,
        ReadOnlySpan<(ulong Address, ulong Bytes)> activeRanges = default,
        bool allowRetiredPrivate = false)
    {
        if (!IsBackingRangeValid(
                address: address,
                size: bytes))
        {
            return MappedTextureSnapshotStatus.MappingUnavailable;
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
                return MappedTextureSnapshotStatus.MappingUnavailable;
            }

            var status = AssessTextureSnapshotRanges(
                address: address,
                bytes: bytes,
                expected: expected,
                allowUntracked: allowUntracked,
                activeRanges: activeRanges);

            if (status == MappedTextureSnapshotStatus.Untracked
                && allowRetiredPrivate
                && expected.IsDefaultOrEmpty
                && activeRanges.IsEmpty)
            {
                return CaptureRetiredPrivateTexture(
                    address: address,
                    bytes: bytes,
                    read: read);
            }

            if (status != MappedTextureSnapshotStatus.Available)
            {
                return status;
            }

            return read()
                ? MappedTextureSnapshotStatus.Captured
                : MappedTextureSnapshotStatus.ReadFailed;
        }
        catch (OutOfMemoryException)
        {
            return MappedTextureSnapshotStatus.MappingUnavailable;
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

    // Whole CPU uploads predate mapped backing proofs. Live reservations still exclude
    // paths that could sample stale GPU data while a resource owns the address.
    private static MappedTextureSnapshotStatus CaptureRetiredPrivateTexture(
        ulong address,
        ulong bytes,
        Func<bool> read)
    {
        var authority = TextureGpuReservations.AssessVirtualRead(
            address: address,
            bytes: bytes);

        if (authority != MappedTextureSnapshotStatus.Available)
        {
            return authority;
        }

        var before = ReadUnmappedTransferDestination(
            address: address,
            size: bytes,
            requireWritable: false);

        if (before.Status != CommittedPrivateBackingStatus)
        {
            return MappedTextureSnapshotStatus.PrivateBackingUnavailable;
        }

        if (!read())
        {
            return MappedTextureSnapshotStatus.ReadFailed;
        }

        var after = ReadUnmappedTransferDestination(
            address: address,
            size: bytes,
            requireWritable: false);

        return after.Status == CommittedPrivateBackingStatus
            && before
                .Runs.AsSpan()
                .SequenceEqual(other: after.Runs.AsSpan())
                ? MappedTextureSnapshotStatus.CapturedRetiredPrivate
                : MappedTextureSnapshotStatus.MappingChanged;
    }

    private static MappedTextureSnapshotStatus AssessTextureSnapshotRanges(
        ulong address,
        ulong bytes,
        ImmutableArray<Run> expected,
        bool allowUntracked,
        ReadOnlySpan<(ulong Address, ulong Bytes)> activeRanges)
    {
        if (activeRanges.IsEmpty || !expected.IsDefaultOrEmpty)
        {
            var whole = AssessTextureSnapshotRange(
                address: address,
                bytes: bytes,
                expected: expected,
                allowUntracked: allowUntracked);

            if (activeRanges.IsEmpty || whole != MappedTextureSnapshotStatus.Available)
            {
                return whole;
            }
        }

        var end = address + bytes;
        var next = address;

        foreach (var range in activeRanges)
        {
            if (range.Address < next || range.Address >= end || range.Bytes == 0 || range.Bytes > end - range.Address)
            {
                return MappedTextureSnapshotStatus.MappingUnavailable;
            }

            if (expected.IsDefaultOrEmpty)
            {
                var status = AssessTextureSnapshotRange(
                    address: range.Address,
                    bytes: range.Bytes,
                    expected: default(ImmutableArray<Run>),
                    allowUntracked: allowUntracked);

                if (status != MappedTextureSnapshotStatus.Available)
                {
                    return status;
                }
            }

            next = range.Address + range.Bytes;
        }

        return MappedTextureSnapshotStatus.Available;
    }

    private static MappedTextureSnapshotStatus AssessTextureSnapshotRange(
        ulong address,
        ulong bytes,
        ImmutableArray<Run> expected,
        bool allowUntracked)
    {
        var current = ReadMappedBacking(
            address: address,
            size: bytes,
            maximumViews: MaximumTransferSnapshotViews,
            maximumRuns: MaximumTransferSnapshotRuns,
            requireWritable: false);

        if (current.Status != "complete")
        {
            if (!expected.IsDefaultOrEmpty
                || current.Status != "missing-tracked-view"
                || Views.SnapshotOverlaps(
                        address: address,
                        size: bytes)
                    .Length
                != 0)
            {
                return MappedTextureSnapshotStatus.MappingUnavailable;
            }

            return allowUntracked
                ? MappedTextureSnapshotStatus.Available
                : MappedTextureSnapshotStatus.Untracked;
        }

        if (!expected.IsDefaultOrEmpty
            && !current
                .Runs.AsSpan()
                .SequenceEqual(other: expected.AsSpan()))
        {
            return MappedTextureSnapshotStatus.MappingChanged;
        }

        return TextureGpuReservations.AssessRead(
            address: address,
            bytes: bytes,
            runs: current.Runs);
    }
}
