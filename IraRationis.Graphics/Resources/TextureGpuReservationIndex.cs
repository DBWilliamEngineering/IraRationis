// /*
//  * @file TextureGpuReservationIndex.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\TextureGpuReservationIndex.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file TextureGpuReservationIndex.cs
 * @description Resolves mapped texture authority across GPU resource lifetimes.
 * @author Damon William
 * @date 2026-12-04
 * @details The mapping owner serializes registration, remaps, retirement and snapshots.
 */

using System.Collections.Immutable;
using IraRationis.Graphics.Resources.Models;
using Range = (ulong Start, long Generation, ulong End);
using Run = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.Resources;

public sealed class TextureGpuReservationIndex
{
    private readonly Dictionary<long, Range> _byGeneration = new();

    private readonly int _capacity;

    private readonly SortedSet<Range> _live = new();

    private readonly ulong _maximumReservationBytes;

    private readonly PhysicalGpuWriteHistory _physical;

    private bool _complete = true;

    public TextureGpuReservationIndex(
        int capacity,
        ulong maximumReservationBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: capacity);
        ArgumentOutOfRangeException.ThrowIfZero(value: maximumReservationBytes);
        _capacity = capacity;
        _maximumReservationBytes = maximumReservationBytes;
        _physical = new PhysicalGpuWriteHistory(capacity: capacity);
    }

    public void MarkIncomplete()
    {
        _complete = false;
    }

    public bool TryReserve(
        long generation,
        ulong address,
        ulong bytes)
    {
        if (!_complete
            || generation <= 0
            || !ValidRange(
                address: address,
                bytes: bytes)
            || bytes > _maximumReservationBytes)
        {
            MarkIncomplete();

            return false;
        }

        var range = (address, generation, address + bytes);

        if (_byGeneration.TryGetValue(
                key: generation,
                value: out var existing)
            && existing == range)
        {
            return true;
        }

        if (_live.Count >= _capacity
            || !_byGeneration.TryAdd(
                key: generation,
                value: range)
            || !_live.Add(item: range))
        {
            MarkIncomplete();

            return false;
        }

        return true;
    }

    public void Retire(
        long generation)
    {
        if (_byGeneration.Remove(
                key: generation,
                value: out var range))
        {
            _ = _live.Remove(item: range);
        }
    }

    public bool ObserveReservedBacking(
        ulong section,
        ulong offset,
        ulong bytes)
    {
        if (!_complete
            || !_physical.TryAdd(
                section: section,
                offset: offset,
                bytes: bytes))
        {
            MarkIncomplete();

            return false;
        }

        return true;
    }

    public void ObserveMapping(
        ulong address,
        ulong bytes,
        ulong section,
        ulong offset)
    {
        if (!_complete || _live.Count == 0)
        {
            return;
        }

        if (!ValidRange(
                address: address,
                bytes: bytes)
            || bytes > ulong.MaxValue - offset)
        {
            MarkIncomplete();

            return;
        }

        var end = address + bytes;

        foreach (var reservation in Candidates(
                     address: address,
                     end: end))
        {
            if (reservation.End <= address)
            {
                continue;
            }

            var start = Math.Max(
                val1: address,
                val2: reservation.Start);

            var length = Math.Min(
                    val1: end,
                    val2: reservation.End)
                - start;

            if (!ObserveReservedBacking(
                    section: section,
                    offset: offset + (start - address),
                    bytes: length))
            {
                return;
            }
        }
    }

    public MappedTextureSnapshotStatus AssessRead(
        ulong address,
        ulong bytes,
        ImmutableArray<Run> runs)
    {
        var virtualAuthority = AssessVirtualRead(
            address: address,
            bytes: bytes);

        if (virtualAuthority != MappedTextureSnapshotStatus.Available)
        {
            return virtualAuthority;
        }

        if (!PhysicalBackingRanges.Covers(
                runs: runs,
                bytes: bytes))
        {
            return MappedTextureSnapshotStatus.MappingUnavailable;
        }

        return _physical.HasOverlap(runs: runs)
            ? MappedTextureSnapshotStatus.HistoricalPhysicalOverlap
            : MappedTextureSnapshotStatus.Available;
    }

    public MappedTextureSnapshotStatus AssessVirtualRead(
        ulong address,
        ulong bytes)
    {
        if (!_complete)
        {
            return MappedTextureSnapshotStatus.HistoryIncomplete;
        }

        if (!ValidRange(
                address: address,
                bytes: bytes))
        {
            return MappedTextureSnapshotStatus.MappingUnavailable;
        }

        foreach (var reservation in Candidates(
                     address: address,
                     end: address + bytes))
        {
            if (reservation.End > address)
            {
                return MappedTextureSnapshotStatus.LiveGpuReservation;
            }
        }

        return MappedTextureSnapshotStatus.Available;
    }

    private SortedSet<Range> Candidates(
        ulong address,
        ulong end)
    {
        // O(log n + k) for k starts within one maximum allocation of the requested range.
        var earliest = address >= _maximumReservationBytes
            ? address - _maximumReservationBytes + 1
            : 0;

        return _live.GetViewBetween(
            lowerValue: (earliest, long.MinValue, 0),
            upperValue: (end - 1, long.MaxValue, ulong.MaxValue));
    }

    private static bool ValidRange(
        ulong address,
        ulong bytes)
    {
        return address != 0 && bytes != 0 && bytes <= ulong.MaxValue - address;
    }
}
