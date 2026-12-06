// /*
//  * @file GpuWriteRangeHistory.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\GpuWriteRangeHistory.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Resources;

/// <summary>Conservative historical union. Caller serializes access; no removal on free.</summary>
internal sealed class GpuWriteRangeHistory
{
    private readonly int _capacity;

    private readonly List<(ulong Start, ulong End)> _ranges = new();

    internal GpuWriteRangeHistory(
        int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: capacity);
        _capacity = capacity;
    }

    internal int Count
    {
        get
        {
            return _ranges.Count;
        }
    }

    internal bool TryAdd(
        ulong start,
        ulong bytes)
    {
        if (start == 0 || bytes == 0 || bytes > ulong.MaxValue - start)
        {
            return false;
        }

        var end = start + bytes;

        var first = LowerBound(
            start: start,
            includeAdjacent: true);

        var last = first;

        while (last < _ranges.Count && _ranges[index: last].Start <= end)
        {
            start = Math.Min(
                val1: start,
                val2: _ranges[index: last].Start);

            end = Math.Max(
                val1: end,
                val2: _ranges[index: last].End);

            last++;
        }

        if (first == last)
        {
            if (_ranges.Count == _capacity)
            {
                return false;
            }

            _ranges.Insert(
                index: first,
                item: (start, end));
        }
        else
        {
            _ranges[index: first] = (start, end);

            if (last - first > 1)
            {
                _ranges.RemoveRange(
                    index: first + 1,
                    count: last - first - 1);
            }
        }

        return true;
    }

    internal bool Overlaps(
        ulong start,
        ulong bytes)
    {
        if (start == 0 || bytes == 0 || bytes > ulong.MaxValue - start)
        {
            return true;
        }

        return TryGetOverlap(
            start: start,
            bytes: bytes,
            range: out var _);
    }

    // Diagnostic query only: invalid ranges still fail closed through Overlaps.
    internal bool TryGetOverlap(
        ulong start,
        ulong bytes,
        out (ulong Start, ulong End) range)
    {
        range = default((ulong Start, ulong End));

        if (start == 0 || bytes == 0 || bytes > ulong.MaxValue - start)
        {
            return false;
        }

        var index = LowerBound(
            start: start,
            includeAdjacent: false);

        if (index >= _ranges.Count || _ranges[index: index].Start >= start + bytes)
        {
            return false;
        }

        range = _ranges[index: index];

        return true;
    }

    private int LowerBound(
        ulong start,
        bool includeAdjacent)
    {
        var low = 0;
        var high = _ranges.Count;

        while (low < high)
        {
            var middle = low + ((high - low) >> 1);
            var end = _ranges[index: middle].End;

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
