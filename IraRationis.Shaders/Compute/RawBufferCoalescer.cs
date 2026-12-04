/*
 * @file RawBufferCoalescer.cs
 * @description Executes the decoded raw-buffer record and bin merges in workgroup barrier order.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Numerics;

namespace IraRationis.Shaders.Compute;

public static class RawBufferCoalescer
{
    private const uint Empty = uint.MaxValue;
    private const uint SizeMask = 0x00FFFFFF;
    private const uint FlagsMask = ~SizeMask;

    public static bool TryApply(in RawBufferCoalescingParameters parameters, Span<uint> records, Span<uint> bins,
        Span<uint> accesses, Span<ulong> writes, out string reason)
    {
        reason = "invalid parameters or scratch extent";
        var count = parameters.BinCount;

        if (count is <= 0 or > RawBufferCoalescingParameters.MaximumBins || count > bins.Length ||
            parameters.BinBytes == 0 || parameters.HeaderBytes == 0 || parameters.SizeShift is < 0 or > 31 ||
            records.IsEmpty || accesses.Length != records.Length || writes.Length != (records.Length + 63) / 64)
        {
            return false;
        }

        accesses.Clear();
        writes.Clear();
        Span<uint> trailing = stackalloc uint[count];
        Span<uint> leading = stackalloc uint[count];
        var buffer = new CoalescingBuffer(records, accesses, writes);
        buffer.BeginPhase();

        // O(bin count + headers visited). Each scan advances by two headers and the payload.
        for (var bin = 0; bin < count; bin++)
        {
            if (!TryScanBin(ref buffer, parameters, (uint)bin, bins[bin], out trailing[bin], out leading[bin]))
            {
                reason = $"bin {bin} record scan exceeded bounds or overlapped another lane";

                return false;
            }
        }

        Span<byte> binWritePhase = stackalloc byte[count];
        binWritePhase.Clear();
        var levels = BitOperations.TrailingZeroCount((uint)count);

        // The number of pairs halves at each barrier, so total merge work is O(bin count).
        for (var level = 1; level <= levels; level++)
        {
            buffer.BeginPhase();
            var pairWidth = 1 << level;
            var half = pairWidth >> 1;

            for (var left = 0; left < count; left += pairWidth)
            {
                var right = left + half;

                if (!TryMergeBins(ref buffer, parameters, (uint)left, trailing[left], leading[right], bins[..count],
                        binWritePhase, (byte)level, out var merged))
                {
                    reason = $"level {level}, bin pair {left}/{right} exceeded bounds or overlapped another lane";

                    return false;
                }

                if (!merged)
                {
                    trailing[left] = (uint)Math.Max((int)trailing[left], (int)trailing[right]);
                    leading[left] = Math.Min(leading[left], leading[right]);
                }
                else if (leading[right] != trailing[right])
                {
                    trailing[left] = trailing[right];
                }
            }
        }

        reason = string.Empty;

        return true;
    }

    private static bool TryScanBin(ref CoalescingBuffer buffer, in RawBufferCoalescingParameters parameters,
        uint bin, uint start, out uint trailing, out uint leading)
    {
        trailing = leading = Empty;

        if (start == Empty)
        {
            return true;
        }

        if (!buffer.TryRead(start, bin, out var header) ||
            !TryRecordExtent(parameters, start, header, out _, out var next))
        {
            return false;
        }

        var run = (int)header >= 0 ? start : Empty;
        var size = header & SizeMask;
        trailing = leading = run;

        while (BinFor(parameters, next) == bin)
        {
            var current = next;

            if (!buffer.TryRead(current, bin, out var currentHeader) ||
                !TryRecordExtent(parameters, current, currentHeader, out _, out next))
            {
                return false;
            }

            if ((int)currentHeader < 0)
            {
                if (run != Empty &&
                    (!TryRecordExtent(parameters, run, size, out var footer, out _) ||
                     !buffer.TryWritePair(run, footer, bin, PackSize(header, size))))
                {
                    return false;
                }

                run = Empty;
                size = 0;

                continue;
            }

            if (leading == Empty)
            {
                leading = run;
            }

            if (run == Empty)
            {
                header = currentHeader;
                trailing = run = current;
                size = currentHeader & SizeMask;
            }
            else
            {
                size = unchecked(size + (currentHeader & SizeMask) + parameters.MergeSizeBias);
            }
        }

        if (run == Empty)
        {
            return true;
        }

        var lastFooter = next - parameters.HeaderBytes;
        var actualSize = (lastFooter - run - parameters.HeaderBytes) >> parameters.SizeShift;

        return buffer.TryWritePair(run, lastFooter, bin, PackSize(header, actualSize));
    }

    private static bool TryMergeBins(ref CoalescingBuffer buffer, in RawBufferCoalescingParameters parameters,
        uint lane, uint left, uint right, scoped Span<uint> bins, scoped Span<byte> binWritePhase, byte level,
        out bool merged)
    {
        merged = false;

        if (left == Empty || right == Empty)
        {
            return true;
        }

        if (!buffer.TryRead(left, lane, out var leftHeader) ||
            !TryRecordExtent(parameters, left, leftHeader, out _, out var next))
        {
            return false;
        }

        if (next != right)
        {
            return true;
        }

        if (!buffer.TryRead(right, lane, out var rightHeader))
        {
            return false;
        }

        var combined = PackSize(leftHeader, unchecked(leftHeader + rightHeader + parameters.MergeSizeBias));
        var rightBin = BinFor(parameters, right);

        if (rightBin >= (uint)bins.Length ||
            !TryRecordExtent(parameters, left, combined, out var footer, out var afterMerge))
        {
            return false;
        }

        var newStart = BinFor(parameters, afterMerge) == rightBin ? afterMerge : Empty;

        if ((binWritePhase[(int)rightBin] == level && bins[(int)rightBin] != newStart) ||
            !buffer.TryWritePair(left, footer, lane, combined))
        {
            return false;
        }

        bins[(int)rightBin] = newStart;
        binWritePhase[(int)rightBin] = level;
        merged = true;

        return true;
    }

    private static bool TryRecordExtent(in RawBufferCoalescingParameters parameters, uint header, uint packed,
        out uint footer, out uint next)
    {
        footer = next = 0;
        var end = (ulong)header + parameters.HeaderBytes + ((ulong)(packed & SizeMask) << parameters.SizeShift);
        var following = end + parameters.HeaderBytes;

        if (following > uint.MaxValue)
        {
            return false;
        }

        footer = (uint)end;
        next = (uint)following;

        return true;
    }

    private static uint PackSize(uint header, uint size)
    {
        return (header & FlagsMask) | (size & SizeMask);
    }

    private static uint BinFor(in RawBufferCoalescingParameters parameters, uint offset)
    {
        return unchecked(offset - parameters.BinOrigin) / parameters.BinBytes;
    }
}
