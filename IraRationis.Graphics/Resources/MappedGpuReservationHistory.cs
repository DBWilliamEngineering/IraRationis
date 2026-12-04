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
    private readonly GpuWriteRangeHistory _virtual;
    private readonly Dictionary<ulong, GpuWriteRangeHistory> _physical = new();
    private readonly int _capacity;
    private int _intervals;
    private bool _complete = true;

    public MappedGpuReservationHistory(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
        _virtual = new GpuWriteRangeHistory(capacity);
    }

    public void MarkIncomplete()
    {
        _complete = false;
    }

    public bool ReserveVirtual(ulong address, ulong bytes)
    {
        if (!_complete || !_virtual.TryAdd(address, bytes))
        {
            MarkIncomplete();

            return false;
        }

        return true;
    }

    public bool NeedsMappingObservation(ulong address, ulong bytes)
    {
        return _complete && _virtual.Overlaps(address, bytes);
    }

    // Observe at reservation time for existing views, and on every new mapping.
    // Physical offset zero is valid; encode it as one for the shared range index.
    public bool ObserveMapping(ulong address, ulong bytes, ulong section, ulong offset)
    {
        if (!_complete || address == 0 || bytes == 0 || bytes > ulong.MaxValue - address ||
            section == 0 || offset == ulong.MaxValue || bytes > ulong.MaxValue - offset - 1)
        {
            MarkIncomplete();

            return false;
        }

        var end = address + bytes;
        var cursor = address;

        while (cursor < end && _virtual.TryGetOverlap(cursor, end - cursor, out var reservation))
        {
            var start = Math.Max(cursor, reservation.Start);
            var stop = Math.Min(end, reservation.End);
            var physicalStart = offset + (start - address) + 1;

            if (!_physical.TryGetValue(section, out var history))
            {
                if (_physical.Count >= _capacity)
                {
                    MarkIncomplete();

                    return false;
                }

                history = new GpuWriteRangeHistory(_capacity);
                _physical.Add(section, history);
            }

            var before = history.Count;

            if (!history.TryAdd(physicalStart, stop - start))
            {
                MarkIncomplete();

                return false;
            }

            _intervals += history.Count - before;

            if (_intervals > _capacity)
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
    public bool AllowsWrite(ulong address, ulong bytes, ImmutableArray<Run> runs)
    {
        if (!_complete || _virtual.Overlaps(address, bytes) || !PhysicalBackingRanges.Covers(runs, bytes))
        {
            return false;
        }

        foreach (var run in runs)
        {
            if (run.ByteOffset == ulong.MaxValue || run.ByteLength > ulong.MaxValue - run.ByteOffset - 1 ||
                (_physical.TryGetValue(run.SectionId, out var history) &&
                 history.Overlaps(run.ByteOffset + 1, run.ByteLength)))
            {
                return false;
            }
        }

        return true;
    }
}
