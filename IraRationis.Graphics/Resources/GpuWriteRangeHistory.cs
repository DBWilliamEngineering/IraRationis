// SPDX-License-Identifier: GPL-3.0-or-later

namespace IraRationis.Graphics.Resources;

/// <summary>Conservative historical union. Caller serializes access; no removal on free.</summary>
internal sealed class GpuWriteRangeHistory
{
    private readonly int _capacity;
    private readonly List<(ulong Start, ulong End)> _ranges = new();

    internal int Count
    {
        get
        {
            return _ranges.Count;
        }
    }

    internal GpuWriteRangeHistory(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
    }

    internal bool TryAdd(ulong start, ulong bytes)
    {
        if (start == 0 || bytes == 0 || bytes > ulong.MaxValue - start)
        {
            return false;
        }

        var end = start + bytes;
        var first = LowerBound(start, true);
        var last = first;

        while (last < _ranges.Count && _ranges[last].Start <= end)
        {
            start = Math.Min(start, _ranges[last].Start);
            end = Math.Max(end, _ranges[last].End);
            last++;
        }

        if (first == last)
        {
            if (_ranges.Count == _capacity)
            {
                return false;
            }

            _ranges.Insert(first, (start, end));
        }
        else
        {
            _ranges[first] = (start, end);

            if (last - first > 1)
            {
                _ranges.RemoveRange(first + 1, last - first - 1);
            }
        }

        return true;
    }

    internal bool Overlaps(ulong start, ulong bytes)
    {
        if (start == 0 || bytes == 0 || bytes > ulong.MaxValue - start)
        {
            return true;
        }

        return TryGetOverlap(start, bytes, out _);
    }

    // Diagnostic query only: invalid ranges still fail closed through Overlaps.
    internal bool TryGetOverlap(ulong start, ulong bytes, out (ulong Start, ulong End) range)
    {
        range = default;

        if (start == 0 || bytes == 0 || bytes > ulong.MaxValue - start)
        {
            return false;
        }

        var index = LowerBound(start, false);

        if (index >= _ranges.Count || _ranges[index].Start >= start + bytes)
        {
            return false;
        }

        range = _ranges[index];

        return true;
    }

    private int LowerBound(ulong start, bool includeAdjacent)
    {
        var low = 0;
        var high = _ranges.Count;

        while (low < high)
        {
            var middle = low + ((high - low) >> 1);
            var end = _ranges[middle].End;

            if (end < start || (!includeAdjacent && end == start))
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }
}
