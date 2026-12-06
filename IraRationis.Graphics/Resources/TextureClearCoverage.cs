// SPDX-License-Identifier: GPL-3.0-or-later

using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.Resources;

/// <summary>
/// Proves coverage of a single texture subresource by the union of clear rectangles.
/// Geometry only: this is not GPU completion, ownership, or cross-queue synchronization.
/// </summary>
internal static class TextureClearCoverage
{
    internal const int MaximumRectangles = 4096;

    internal static bool Covers(ReadOnlySpan<RECT> rectangles, int width, int height)
    {
        if (width <= 0 || height <= 0 || rectangles.Length > MaximumRectangles)
        {
            return false;
        }

        if (rectangles.IsEmpty)
        {
            return true;
        }

        foreach (ref readonly var rect in rectangles)
        {
            if (rect.left <= 0 && rect.top <= 0 && rect.right >= width && rect.bottom >= height)
            {
                return true;
            }
        }

        if (rectangles.Length == 1)
        {
            return false;
        }

        // Clip to the surface. Half-open intervals avoid double-counting shared edges.
        // The two sorts and interval updates take O(R log R) time and O(R) space.
        var events = new CoverageEvent[rectangles.Length * 2];
        var coordinates = new int[events.Length + 2];
        var eventCount = 0;
        var coordinateCount = 2;
        coordinates[0] = 0;
        coordinates[1] = height;

        foreach (ref readonly var rect in rectangles)
        {
            var left = Math.Clamp(rect.left, 0, width);
            var right = Math.Clamp(rect.right, 0, width);
            var top = Math.Clamp(rect.top, 0, height);
            var bottom = Math.Clamp(rect.bottom, 0, height);

            if (left >= right || top >= bottom)
            {
                continue;
            }

            events[eventCount++] = new CoverageEvent(left, top, bottom, 1);
            events[eventCount++] = new CoverageEvent(right, top, bottom, -1);
            coordinates[coordinateCount++] = top;
            coordinates[coordinateCount++] = bottom;
        }

        if (eventCount == 0)
        {
            return false;
        }

        Array.Sort(events, 0, eventCount);
        Array.Sort(coordinates, 0, coordinateCount);

        var unique = 1;
        for (var index = 1; index < coordinateCount; index++)
        {
            if (coordinates[index] != coordinates[unique - 1])
            {
                coordinates[unique++] = coordinates[index];
            }
        }

        var intervals = unique - 1;
        var minimum = new int[intervals * 4];
        var lazy = new int[minimum.Length];
        var previousX = 0;
        var next = 0;

        while (next < eventCount)
        {
            var x = events[next].X;

            // All nonempty vertical slabs must be covered at every Y interval.
            // Events at the same X are applied as a group, not tested individually.
            if (x > previousX && minimum[1] <= 0)
            {
                return false;
            }

            do
            {
                var item = events[next++];
                var first = Array.BinarySearch(coordinates, 0, unique, item.Top);
                var end = Array.BinarySearch(coordinates, 0, unique, item.Bottom);
                Update(minimum, lazy, 1, 0, intervals, first, end, item.Delta);
            }
            while (next < eventCount && events[next].X == x);

            previousX = x;
        }

        // If the final event was before the right edge, the last slab is uncovered.
        return previousX == width;
    }

    // A balanced interval tree has logarithmic depth (at most 14 here).
    // Each entry is the minimum active coverage across its coordinate interval.
    private static void Update(Span<int> minimum, Span<int> lazy, int node, int left, int right,
        int first, int end, int delta)
    {
        if (first <= left && right <= end)
        {
            minimum[node] += delta;
            lazy[node] += delta;

            return;
        }

        var middle = left + (right - left) / 2;
        if (first < middle)
        {
            Update(minimum, lazy, node * 2, left, middle, first, end, delta);
        }

        if (end > middle)
        {
            Update(minimum, lazy, node * 2 + 1, middle, right, first, end, delta);
        }

        minimum[node] = lazy[node] + Math.Min(minimum[node * 2], minimum[node * 2 + 1]);
    }

    private readonly record struct CoverageEvent(int X, int Top, int Bottom, int Delta) : IComparable<CoverageEvent>
    {
        public int CompareTo(CoverageEvent other)
        {
            return X.CompareTo(other.X);
        }
    }
}
