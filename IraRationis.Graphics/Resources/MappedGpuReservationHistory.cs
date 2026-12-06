// /*
//  * @file MappedGpuReservationHistory.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\MappedGpuReservationHistory.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file        MappedGpuReservationHistory.cs
 * @description Retains GPU reservation exclusions across physical aliases and remaps.
 * @date        2026-12-04
 * @details     Caller serializes access with its mapping lifecycle lock.
 */
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Immutable;
using Run = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.Resources;

public sealed class MappedGpuReservationHistory
{
    private readonly PhysicalGpuWriteHistory _physical;

    private readonly GpuWriteRangeHistory _virtual;

    private bool _complete = true;

    public MappedGpuReservationHistory(
        int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: capacity);
        _virtual = new GpuWriteRangeHistory(capacity: capacity);
        _physical = new PhysicalGpuWriteHistory(capacity: capacity);
    }

    public void MarkIncomplete()
    {
        _complete = false;
    }

    public bool ReserveVirtual(
        ulong address,
        ulong bytes)
    {
        if (!_complete
            || !_virtual.TryAdd(
                start: address,
                bytes: bytes))
        {
            MarkIncomplete();

            return false;
        }

        return true;
    }

    public bool NeedsMappingObservation(
        ulong address,
        ulong bytes)
    {
        return _complete
            && _virtual.Overlaps(
                start: address,
                bytes: bytes);
    }

    // Observe at reservation time for existing views, and on every new mapping.
    // Physical offset zero is valid; encode it as one for the shared range index.
    public bool ObserveMapping(
        ulong address,
        ulong bytes,
        ulong section,
        ulong offset)
    {
        if (!_complete
            || address == 0
            || bytes == 0
            || bytes > ulong.MaxValue - address
            || section == 0
            || offset == ulong.MaxValue
            || bytes > ulong.MaxValue - offset - 1)
        {
            MarkIncomplete();

            return false;
        }

        var end = address + bytes;
        var cursor = address;

        while (cursor < end
               && _virtual.TryGetOverlap(
                   start: cursor,
                   bytes: end - cursor,
                   range: out var reservation))
        {
            var start = Math.Max(
                val1: cursor,
                val2: reservation.Start);

            var stop = Math.Min(
                val1: end,
                val2: reservation.End);

            if (!_physical.TryAdd(
                    section: section,
                    offset: offset + (start - address),
                    bytes: stop - start))
            {
                MarkIncomplete();

                return false;
            }

            cursor = stop;
        }

        return true;
    }

    // This is an exclusion proof for a complete overwrite, not proof of valid source contents.
    // History survives unmap/free; no eviction or inferred ownership transfer.
    public bool AllowsWrite(
        ulong address,
        ulong bytes,
        ImmutableArray<Run> runs)
    {
        return _complete
            && !_virtual.Overlaps(
                start: address,
                bytes: bytes)
            && PhysicalBackingRanges.Covers(
                runs: runs,
                bytes: bytes)
            && !_physical.HasOverlap(runs: runs);
    }
}
