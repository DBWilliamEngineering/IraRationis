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

public static unsafe partial class PhysicalPageModule
{
    private const int MaximumTextureGpuReservations = 65536;
    private const ulong MaximumTextureReservationBytes = 512UL << 20;
    private static readonly TextureGpuReservationIndex TextureGpuReservations =
        new(MaximumTextureGpuReservations, MaximumTextureReservationBytes);

    public static bool ReserveTextureGpuBacking(long generation, ulong address, ulong bytes)
    {
        lock (ViewGate)
        {
            try
            {
                if (!TextureGpuReservations.TryReserve(generation, address, bytes))
                {
                    return false;
                }

                var end = address + bytes;

                foreach (var entry in Views.SnapshotOverlaps(address, bytes))
                {
                    var start = Math.Max(address, entry.Key);
                    var stop = Math.Min(end, entry.Key + entry.Value.Size);
                    var section = GetBackingSectionIdentity(entry.Value.Slice.Section);
                    var offset = checked(entry.Value.Slice.Index * PageSize + (start - entry.Key));

                    if (!TextureGpuReservations.ObserveReservedBacking(section, offset, stop - start))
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

    public static void RetireTextureGpuBacking(long generation)
    {
        lock (ViewGate)
        {
            TextureGpuReservations.Retire(generation);
        }
    }

    public static MappedTextureSnapshotStatus CaptureSampledTextureBacking(ulong address, ulong bytes,
        ImmutableArray<Run> expected, bool allowUntracked, Func<bool> read,
        ReadOnlySpan<(ulong Address, ulong Bytes)> activeRanges = default, bool allowRetiredPrivate = false)
    {
        if (!IsBackingRangeValid(address, bytes))
        {
            return MappedTextureSnapshotStatus.MappingUnavailable;
        }

        var lastError = Marshal.GetLastSystemError();
        var entered = false;

        try
        {
            Monitor.TryEnter(ViewGate, TransferSnapshotWaitMilliseconds, ref entered);

            if (!entered)
            {
                return MappedTextureSnapshotStatus.MappingUnavailable;
            }

            var status = AssessTextureSnapshotRanges(address, bytes, expected, allowUntracked, activeRanges);

            if (status == MappedTextureSnapshotStatus.Untracked && allowRetiredPrivate &&
                expected.IsDefaultOrEmpty && activeRanges.IsEmpty)
            {
                return CaptureRetiredPrivateTexture(address, bytes, read);
            }

            if (status != MappedTextureSnapshotStatus.Available)
            {
                return status;
            }

            return read() ? MappedTextureSnapshotStatus.Captured : MappedTextureSnapshotStatus.ReadFailed;
        }
        catch (OutOfMemoryException)
        {
            return MappedTextureSnapshotStatus.MappingUnavailable;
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

    // Whole CPU uploads predate mapped backing proofs. Live reservations still exclude
    // paths that could sample stale GPU data while a resource owns the address.
    private static MappedTextureSnapshotStatus CaptureRetiredPrivateTexture(ulong address, ulong bytes, Func<bool> read)
    {
        var authority = TextureGpuReservations.AssessVirtualRead(address, bytes);

        if (authority != MappedTextureSnapshotStatus.Available)
        {
            return authority;
        }

        var before = ReadUnmappedTransferDestination(address, bytes, requireWritable: false);

        if (before.Status != CommittedPrivateBackingStatus)
        {
            return MappedTextureSnapshotStatus.PrivateBackingUnavailable;
        }

        if (!read())
        {
            return MappedTextureSnapshotStatus.ReadFailed;
        }

        var after = ReadUnmappedTransferDestination(address, bytes, requireWritable: false);

        return after.Status == CommittedPrivateBackingStatus && before.Runs.AsSpan().SequenceEqual(after.Runs.AsSpan())
            ? MappedTextureSnapshotStatus.CapturedRetiredPrivate
            : MappedTextureSnapshotStatus.MappingChanged;
    }

    private static MappedTextureSnapshotStatus AssessTextureSnapshotRanges(ulong address, ulong bytes,
        ImmutableArray<Run> expected, bool allowUntracked, ReadOnlySpan<(ulong Address, ulong Bytes)> activeRanges)
    {
        if (activeRanges.IsEmpty || !expected.IsDefaultOrEmpty)
        {
            var whole = AssessTextureSnapshotRange(address, bytes, expected, allowUntracked);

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
                var status = AssessTextureSnapshotRange(range.Address, range.Bytes, default, allowUntracked);

                if (status != MappedTextureSnapshotStatus.Available)
                {
                    return status;
                }
            }

            next = range.Address + range.Bytes;
        }

        return MappedTextureSnapshotStatus.Available;
    }

    private static MappedTextureSnapshotStatus AssessTextureSnapshotRange(ulong address, ulong bytes,
        ImmutableArray<Run> expected, bool allowUntracked)
    {
        var current = ReadMappedBacking(address, bytes, MaximumTransferSnapshotViews, MaximumTransferSnapshotRuns,
            requireWritable: false);

        if (current.Status != "complete")
        {
            if (!expected.IsDefaultOrEmpty || current.Status != "missing-tracked-view" ||
                Views.SnapshotOverlaps(address, bytes).Length != 0)
            {
                return MappedTextureSnapshotStatus.MappingUnavailable;
            }

            return allowUntracked
                ? MappedTextureSnapshotStatus.Available
                : MappedTextureSnapshotStatus.Untracked;
        }

        if (!expected.IsDefaultOrEmpty && !current.Runs.AsSpan().SequenceEqual(expected.AsSpan()))
        {
            return MappedTextureSnapshotStatus.MappingChanged;
        }

        return TextureGpuReservations.AssessRead(address, bytes, current.Runs);
    }
}
