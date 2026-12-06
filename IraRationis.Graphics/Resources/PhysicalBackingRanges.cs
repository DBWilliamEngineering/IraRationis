// /*
//  * @file PhysicalBackingRanges.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\PhysicalBackingRanges.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Collections.Immutable;
using IraRationis.Graphics.Diagnostics.Models;
using Run = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.Resources;

internal static class PhysicalBackingRanges
{
    internal static bool Covers(
        ImmutableArray<Run> runs,
        ulong bytes)
    {
        if (bytes == 0 || runs.IsDefaultOrEmpty)
        {
            return false;
        }

        if (runs.Length == 1)
        {
            var run = runs[index: 0];

            return run.SectionId != 0 && run.ByteLength == bytes && bytes <= ulong.MaxValue - run.ByteOffset;
        }

        return TrySort(
                runs: runs,
                sorted: out var _,
                total: out var total)
            && total == bytes;
    }

    internal static TextureBackingMatch Compare(
        ImmutableArray<Run> first,
        ImmutableArray<Run> second)
    {
        // A single physical run is already sorted. Avoid two arrays and two sorts
        // for the common contiguous mapping, without weakening range validation.
        if (!first.IsDefaultOrEmpty && !second.IsDefaultOrEmpty && first.Length == 1 && second.Length == 1)
        {
            var a = first[index: 0];
            var b = second[index: 0];

            if (!Covers(
                    runs: first,
                    bytes: a.ByteLength)
                || !Covers(
                    runs: second,
                    bytes: b.ByteLength))
            {
                return TextureBackingMatch.Unavailable;
            }

            if (a == b)
            {
                return TextureBackingMatch.Exact;
            }

            if (a.SectionId != b.SectionId
                || a.ByteOffset + a.ByteLength <= b.ByteOffset
                || b.ByteOffset + b.ByteLength <= a.ByteOffset)
            {
                return TextureBackingMatch.Different;
            }

            return TextureBackingMatch.Overlap;
        }

        if (!TrySort(
                runs: first,
                sorted: out var left,
                total: out var leftBytes)
            || !TrySort(
                runs: second,
                sorted: out var right,
                total: out var rightBytes))
        {
            return TextureBackingMatch.Unavailable;
        }

        if (leftBytes == rightBytes
            && SameLogicalBytes(
                first: first,
                second: second))
        {
            return TextureBackingMatch.Exact;
        }

        var i = 0;
        var j = 0;

        while (i < left.Length && j < right.Length)
        {
            var a = left[i];
            var b = right[j];

            if (a.SectionId < b.SectionId
                || (a.SectionId == b.SectionId && a.ByteOffset + a.ByteLength <= b.ByteOffset))
            {
                i++;
            }
            else if (b.SectionId < a.SectionId || b.ByteOffset + b.ByteLength <= a.ByteOffset)
            {
                j++;
            }
            else
            {
                return TextureBackingMatch.Overlap;
            }
        }

        return TextureBackingMatch.Different;
    }

    private static bool TrySort(
        ImmutableArray<Run> runs,
        out Run[] sorted,
        out ulong total)
    {
        sorted = [];
        total = 0;

        if (runs.IsDefaultOrEmpty)
        {
            return false;
        }

        foreach (var run in runs)
        {
            if (run.SectionId == 0
                || run.ByteLength == 0
                || run.ByteLength > ulong.MaxValue - run.ByteOffset
                || run.ByteLength > ulong.MaxValue - total)
            {
                return false;
            }

            total += run.ByteLength;
        }

        sorted = runs.ToArray();

        Array.Sort(
            array: sorted,
            comparison: static (a, b) => a.SectionId == b.SectionId
                ? a.ByteOffset.CompareTo(value: b.ByteOffset)
                : a.SectionId.CompareTo(value: b.SectionId));

        for (var i = 1; i < sorted.Length; i++)
        {
            var previous = sorted[i - 1];
            var next = sorted[i];

            if (previous.SectionId == next.SectionId && previous.ByteOffset + previous.ByteLength > next.ByteOffset)
            {
                return false;
            }
        }

        return true;
    }

    // Compare in guest logical order, never physical sort order. Fragment boundaries alone are immaterial.
    private static bool SameLogicalBytes(
        ImmutableArray<Run> first,
        ImmutableArray<Run> second)
    {
        var i = 0;
        var j = 0;
        ulong x = 0, y = 0;

        while (i < first.Length && j < second.Length)
        {
            var a = first[index: i];
            var b = second[index: j];

            if (a.SectionId != b.SectionId || a.ByteOffset + x != b.ByteOffset + y)
            {
                return false;
            }

            var advance = Math.Min(
                val1: a.ByteLength - x,
                val2: b.ByteLength - y);

            x += advance;
            y += advance;

            if (x == a.ByteLength)
            {
                i++;
                x = 0;
            }

            if (y == b.ByteLength)
            {
                j++;
                y = 0;
            }
        }

        return i == first.Length && j == second.Length;
    }
}
