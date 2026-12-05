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

internal sealed class PhysicalGpuWriteHistory(int capacity)
{
    private readonly Dictionary<ulong, GpuWriteRangeHistory> _sections = new();
    private int _intervals;

    internal bool TryAdd(ulong section, ulong offset, ulong bytes)
    {
        if (section == 0 || offset == ulong.MaxValue || bytes == 0 || bytes > ulong.MaxValue - offset - 1)
        {
            return false;
        }

        if (!_sections.TryGetValue(section, out var history))
        {
            if (_sections.Count >= capacity)
            {
                return false;
            }

            history = new GpuWriteRangeHistory(capacity);
            _sections.Add(section, history);
        }

        var before = history.Count;

        // The interval index reserves zero as an invalid address. Physical offsets start at zero.
        if (!history.TryAdd(offset + 1, bytes))
        {
            return false;
        }

        _intervals += history.Count - before;

        return _intervals <= capacity;
    }

    internal bool HasOverlap(ImmutableArray<Run> runs)
    {
        foreach (var run in runs)
        {
            if (run.ByteOffset == ulong.MaxValue || run.ByteLength > ulong.MaxValue - run.ByteOffset - 1 ||
                (_sections.TryGetValue(run.SectionId, out var history) &&
                 history.Overlaps(run.ByteOffset + 1, run.ByteLength)))
            {
                return true;
            }
        }

        return false;
    }
}
