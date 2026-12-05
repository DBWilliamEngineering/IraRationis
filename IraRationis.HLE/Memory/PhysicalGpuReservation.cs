/*
 * @file        PhysicalGpuReservation.cs
 * @description Connects physical GPU exclusions to the tracked mapping lifecycle.
 * @date        2026-12-04
 * @details     Mapping lease is held through the synchronous CPU publication callback.
 */
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Resources;
using IraRationis.HLE.Memory.Models;
using Run = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.HLE.Memory;

public static unsafe partial class PhysicalPageModule
{
    private const int MaximumPhysicalGpuReservations = 65536;
    private static readonly MappedGpuReservationHistory PhysicalGpuReservations = new(MaximumPhysicalGpuReservations);

    // Graphics reservation lock -> ViewGate. Map/unmap paths never acquire graphics locks.
    public static bool RegisterGpuWritablePhysicalBacking(ulong address, ulong bytes)
    {
        lock (ViewGate)
        {
            try
            {
                if (!PhysicalGpuReservations.ReserveVirtual(address, bytes))
                {
                    return false;
                }

                var end = address + bytes;

                foreach (var entry in Views.SnapshotOverlaps(address, bytes))
                {
                    var start = Math.Max(address, entry.Key);
                    var stop = Math.Min(end, entry.Key + entry.Value.Size);

                    if (!ObserveGpuMapping(start, stop - start, entry.Value.Slice, start - entry.Key))
                    {
                        return false;
                    }
                }

                return true;
            }
            catch (OutOfMemoryException)
            {
                PhysicalGpuReservations.MarkIncomplete();

                return false;
            }
        }
    }

    private static bool ObserveGpuMapping(ulong address, ulong bytes, PhysicalPageSlice slice, ulong delta = 0)
    {
        Debug.Assert(Monitor.IsEntered(ViewGate));

        if (!PhysicalGpuReservations.NeedsMappingObservation(address, bytes))
        {
            return true;
        }

        try
        {
            var section = GetBackingSectionIdentity(slice.Section);
            var offset = checked(slice.Index * PageSize + delta);

            return PhysicalGpuReservations.ObserveMapping(address, bytes, section, offset);
        }
        catch (Exception exception) when (exception is OutOfMemoryException or OverflowException)
        {
            PhysicalGpuReservations.MarkIncomplete();

            return false;
        }
    }

    private static void ObserveTextureGpuMapping(ulong address, ulong bytes, PhysicalPageSlice slice)
    {
        try
        {
            TextureGpuReservations.ObserveMapping(address, bytes, GetBackingSectionIdentity(slice.Section),
                checked(slice.Index * PageSize));
        }
        catch (Exception exception) when (exception is OutOfMemoryException or OverflowException)
        {
            TextureGpuReservations.MarkIncomplete();
        }
    }

    // No GPU or storage waits in this callback. The caller must hold its reservation lock
    // and supply a synchronous, already validated write operation (or null for admission).
    public static bool TryUseMappedBufferBacking(ulong address, ulong bytes, ImmutableArray<Run> expected,
        Action? publish)
    {
        if (!IsBackingRangeValid(address, bytes) || expected.IsDefaultOrEmpty)
        {
            return false;
        }

        var lastError = Marshal.GetLastSystemError();
        var entered = false;

        try
        {
            Monitor.TryEnter(ViewGate, TransferSnapshotWaitMilliseconds, ref entered);

            if (!entered)
            {
                return false;
            }

            var current = ReadMappedBacking(address, bytes, MaximumTransferSnapshotViews, MaximumTransferSnapshotRuns);

            if (current.Status != "complete" || !current.Runs.AsSpan().SequenceEqual(expected.AsSpan()) ||
                !PhysicalGpuReservations.AllowsWrite(address, bytes, current.Runs))
            {
                return false;
            }

            publish?.Invoke();

            return true;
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
}
