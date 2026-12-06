// /*
//  * @file TextureClearCoverage.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\TextureClearCoverage.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.Resources;

/// <summary>
///     Proves coverage of a single texture subresource by the union of clear rectangles.
///     Geometry only: this is not GPU completion, ownership, or cross-queue synchronization.
/// </summary>
internal static class TextureClearCoverage
{
    internal const int MaximumRectangles = 4096;

    internal static bool Covers(
        ReadOnlySpan<RECT> rectangles,
        int width,
        int height)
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
            var left = Math.Clamp(
                value: rect.left,
                min: 0,
                max: width);

            var right = Math.Clamp(
                value: rect.right,
                min: 0,
                max: width);

            var top = Math.Clamp(
                value: rect.top,
                min: 0,
                max: height);

            var bottom = Math.Clamp(
                value: rect.bottom,
                min: 0,
                max: height);

            if (left >= right || top >= bottom)
            {
                continue;
            }

            events[eventCount++] = new CoverageEvent(
                X: left,
                Top: top,
                Bottom: bottom,
                Delta: 1);

            events[eventCount++] = new CoverageEvent(
                X: right,
                Top: top,
                Bottom: bottom,
                Delta: -1);

            coordinates[coordinateCount++] = top;
            coordinates[coordinateCount++] = bottom;
        }

        if (eventCount == 0)
        {
            return false;
        }

        Array.Sort(
            array: events,
            index: 0,
            length: eventCount);

        Array.Sort(
            array: coordinates,
            index: 0,
            length: coordinateCount);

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

                var first = Array.BinarySearch(
                    array: coordinates,
                    index: 0,
                    length: unique,
                    value: item.Top);

                var end = Array.BinarySearch(
                    array: coordinates,
                    index: 0,
                    length: unique,
                    value: item.Bottom);

                Update(
                    minimum: minimum,
                    lazy: lazy,
                    node: 1,
                    left: 0,
                    right: intervals,
                    first: first,
                    end: end,
                    delta: item.Delta);
            }
            while (next < eventCount && events[next].X == x);

            previousX = x;
        }

        // If the final event was before the right edge, the last slab is uncovered.
        return previousX == width;
    }

    // A balanced interval tree has logarithmic depth (at most 14 here).
    // Each entry is the minimum active coverage across its coordinate interval.
    private static void Update(
        Span<int> minimum,
        Span<int> lazy,
        int node,
        int left,
        int right,
        int first,
        int end,
        int delta)
    {
        if (first <= left && right <= end)
        {
            minimum[index: node] += delta;
            lazy[index: node] += delta;

            return;
        }

        var middle = left + (right - left) / 2;

        if (first < middle)
        {
            Update(
                minimum: minimum,
                lazy: lazy,
                node: node * 2,
                left: left,
                right: middle,
                first: first,
                end: end,
                delta: delta);
        }

        if (end > middle)
        {
            Update(
                minimum: minimum,
                lazy: lazy,
                node: node * 2 + 1,
                left: middle,
                right: right,
                first: first,
                end: end,
                delta: delta);
        }

        minimum[index: node] = lazy[index: node]
            + Math.Min(
                val1: minimum[index: node * 2],
                val2: minimum[index: node * 2 + 1]);
    }

    private readonly record struct CoverageEvent(
        int X,
        int Top,
        int Bottom,
        int Delta) : IComparable<CoverageEvent>
    {
        public int CompareTo(
            CoverageEvent other)
        {
            return X.CompareTo(value: other.X);
        }
    }
}
