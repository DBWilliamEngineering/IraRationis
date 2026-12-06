// /*
//  * @file PhysicalGpuReservation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Memory\PhysicalGpuReservation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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

public static partial class PhysicalPageModule
{
    private const int MaximumPhysicalGpuReservations = 65536;

    private static readonly MappedGpuReservationHistory PhysicalGpuReservations
        = new(capacity: MaximumPhysicalGpuReservations);

    // Graphics reservation lock -> ViewGate. Map/unmap paths never acquire graphics locks.
    public static bool RegisterGpuWritablePhysicalBacking(
        ulong address,
        ulong bytes)
    {
        lock (ViewGate)
        {
            try
            {
                if (!PhysicalGpuReservations.ReserveVirtual(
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

                    if (!ObserveGpuMapping(
                            address: start,
                            bytes: stop - start,
                            slice: entry.Value.Slice,
                            delta: start - entry.Key))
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

    private static bool ObserveGpuMapping(
        ulong address,
        ulong bytes,
        PhysicalPageSlice slice,
        ulong delta = 0)
    {
        Debug.Assert(condition: Monitor.IsEntered(obj: ViewGate));

        if (!PhysicalGpuReservations.NeedsMappingObservation(
                address: address,
                bytes: bytes))
        {
            return true;
        }

        try
        {
            var section = GetBackingSectionIdentity(section: slice.Section);
            var offset = checked(slice.Index * PageSize + delta);

            return PhysicalGpuReservations.ObserveMapping(
                address: address,
                bytes: bytes,
                section: section,
                offset: offset);
        }
        catch (Exception exception) when (exception is OutOfMemoryException or OverflowException)
        {
            PhysicalGpuReservations.MarkIncomplete();

            return false;
        }
    }

    private static void ObserveTextureGpuMapping(
        ulong address,
        ulong bytes,
        PhysicalPageSlice slice)
    {
        try
        {
            TextureGpuReservations.ObserveMapping(
                address: address,
                bytes: bytes,
                section: GetBackingSectionIdentity(section: slice.Section),
                offset: checked(slice.Index * PageSize));
        }
        catch (Exception exception) when (exception is OutOfMemoryException or OverflowException)
        {
            TextureGpuReservations.MarkIncomplete();
        }
    }

    // No GPU or storage waits in this callback. The caller must hold its reservation lock
    // and supply a synchronous, already validated write operation (or null for admission).
    public static bool TryUseMappedBufferBacking(
        ulong address,
        ulong bytes,
        ImmutableArray<Run> expected,
        Action? publish)
    {
        if (!IsBackingRangeValid(
                address: address,
                size: bytes)
            || expected.IsDefaultOrEmpty)
        {
            return false;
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
                return false;
            }

            var current = ReadMappedBacking(
                address: address,
                size: bytes,
                maximumViews: MaximumTransferSnapshotViews,
                maximumRuns: MaximumTransferSnapshotRuns);

            if (current.Status != "complete"
                || !current
                    .Runs.AsSpan()
                    .SequenceEqual(other: expected.AsSpan())
                || !PhysicalGpuReservations.AllowsWrite(
                    address: address,
                    bytes: bytes,
                    runs: current.Runs))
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
                Monitor.Exit(obj: ViewGate);
            }

            Marshal.SetLastSystemError(error: lastError);
        }
    }
}
