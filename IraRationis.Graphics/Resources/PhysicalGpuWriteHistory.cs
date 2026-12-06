// /*
//  * @file PhysicalGpuWriteHistory.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\PhysicalGpuWriteHistory.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file PhysicalGpuWriteHistory.cs
 * @description Indexes reserved physical byte ranges by section identity.
 * @author Damon William
 * @date 2026-12-04
 * @details Reservation intervals survive virtual unmapping and resource release.
 */

using System.Collections.Immutable;
using Run = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.Resources;

internal sealed class PhysicalGpuWriteHistory(
    int capacity)
{
    private readonly Dictionary<ulong, GpuWriteRangeHistory> _sections = new();

    private int _intervals;

    internal bool TryAdd(
        ulong section,
        ulong offset,
        ulong bytes)
    {
        if (section == 0 || offset == ulong.MaxValue || bytes == 0 || bytes > ulong.MaxValue - offset - 1)
        {
            return false;
        }

        if (!_sections.TryGetValue(
                key: section,
                value: out var history))
        {
            if (_sections.Count >= capacity)
            {
                return false;
            }

            history = new GpuWriteRangeHistory(capacity: capacity);

            _sections.Add(
                key: section,
                value: history);
        }

        var before = history.Count;

        // The interval index reserves zero as an invalid address. Physical offsets start at zero.
        if (!history.TryAdd(
                start: offset + 1,
                bytes: bytes))
        {
            return false;
        }

        _intervals += history.Count - before;

        return _intervals <= capacity;
    }

    internal bool HasOverlap(
        ImmutableArray<Run> runs)
    {
        foreach (var run in runs)
        {
            if (run.ByteOffset == ulong.MaxValue
                || run.ByteLength > ulong.MaxValue - run.ByteOffset - 1
                || (_sections.TryGetValue(
                        key: run.SectionId,
                        value: out var history)
                    && history.Overlaps(
                        start: run.ByteOffset + 1,
                        bytes: run.ByteLength)))
            {
                return true;
            }
        }

        return false;
    }
}
