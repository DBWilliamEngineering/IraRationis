// /*
//  * @file RawBufferCoalescer.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\RawBufferCoalescer.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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

    public static bool TryApply(
        in RawBufferCoalescingParameters parameters,
        Span<uint> records,
        Span<uint> bins,
        Span<uint> accesses,
        Span<ulong> writes,
        out string reason)
    {
        reason = "invalid parameters or scratch extent";
        var count = parameters.BinCount;

        if (count is <= 0 or > RawBufferCoalescingParameters.MaximumBins
            || count > bins.Length
            || parameters.BinBytes == 0
            || parameters.HeaderBytes == 0
            || parameters.SizeShift is < 0 or > 31
            || records.IsEmpty
            || accesses.Length != records.Length
            || writes.Length != (records.Length + 63) / 64)
        {
            return false;
        }

        accesses.Clear();
        writes.Clear();
        Span<uint> trailing = stackalloc uint[count];
        Span<uint> leading = stackalloc uint[count];

        var buffer = new CoalescingBuffer(
            words: records,
            accesses: accesses,
            writes: writes);

        buffer.BeginPhase();

        // O(bin count + headers visited). Each scan advances by two headers and the payload.
        for (var bin = 0; bin < count; bin++)
        {
            if (!TryScanBin(
                    buffer: ref buffer,
                    parameters: parameters,
                    bin: (uint)bin,
                    start: bins[index: bin],
                    trailing: out trailing[index: bin],
                    leading: out leading[index: bin]))
            {
                reason = $"bin {bin} record scan exceeded bounds or overlapped another lane";

                return false;
            }
        }

        Span<byte> binWritePhase = stackalloc byte[count];
        binWritePhase.Clear();
        var levels = BitOperations.TrailingZeroCount(value: (uint)count);

        // The number of pairs halves at each barrier, so total merge work is O(bin count).
        for (var level = 1; level <= levels; level++)
        {
            buffer.BeginPhase();
            var pairWidth = 1 << level;
            var half = pairWidth >> 1;

            for (var left = 0; left < count; left += pairWidth)
            {
                var right = left + half;

                if (!TryMergeBins(
                        buffer: ref buffer,
                        parameters: parameters,
                        lane: (uint)left,
                        left: trailing[index: left],
                        right: leading[index: right],
                        bins: bins[..count],
                        binWritePhase: binWritePhase,
                        level: (byte)level,
                        merged: out var merged))
                {
                    reason = $"level {level}, bin pair {left}/{right} exceeded bounds or overlapped another lane";

                    return false;
                }

                if (!merged)
                {
                    trailing[index: left] = (uint)Math.Max(
                        val1: (int)trailing[index: left],
                        val2: (int)trailing[index: right]);

                    leading[index: left] = Math.Min(
                        val1: leading[index: left],
                        val2: leading[index: right]);
                }
                else if (leading[index: right] != trailing[index: right])
                {
                    trailing[index: left] = trailing[index: right];
                }
            }
        }

        reason = string.Empty;

        return true;
    }

    private static bool TryScanBin(
        ref CoalescingBuffer buffer,
        in RawBufferCoalescingParameters parameters,
        uint bin,
        uint start,
        out uint trailing,
        out uint leading)
    {
        trailing = leading = Empty;

        if (start == Empty)
        {
            return true;
        }

        if (!buffer.TryRead(
                offset: start,
                lane: bin,
                value: out var header)
            || !TryRecordExtent(
                parameters: parameters,
                header: start,
                packed: header,
                footer: out var _,
                next: out var next))
        {
            return false;
        }

        var run = (int)header >= 0
            ? start
            : Empty;

        var size = header & SizeMask;
        trailing = leading = run;

        while (BinFor(
                   parameters: parameters,
                   offset: next)
               == bin)
        {
            var current = next;

            if (!buffer.TryRead(
                    offset: current,
                    lane: bin,
                    value: out var currentHeader)
                || !TryRecordExtent(
                    parameters: parameters,
                    header: current,
                    packed: currentHeader,
                    footer: out var _,
                    next: out next))
            {
                return false;
            }

            if ((int)currentHeader < 0)
            {
                if (run != Empty
                    && (!TryRecordExtent(
                            parameters: parameters,
                            header: run,
                            packed: size,
                            footer: out var footer,
                            next: out var _)
                        || !buffer.TryWritePair(
                            header: run,
                            footer: footer,
                            lane: bin,
                            value: PackSize(
                                header: header,
                                size: size))))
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

        return buffer.TryWritePair(
            header: run,
            footer: lastFooter,
            lane: bin,
            value: PackSize(
                header: header,
                size: actualSize));
    }

    private static bool TryMergeBins(
        ref CoalescingBuffer buffer,
        in RawBufferCoalescingParameters parameters,
        uint lane,
        uint left,
        uint right,
        scoped Span<uint> bins,
        scoped Span<byte> binWritePhase,
        byte level,
        out bool merged)
    {
        merged = false;

        if (left == Empty || right == Empty)
        {
            return true;
        }

        if (!buffer.TryRead(
                offset: left,
                lane: lane,
                value: out var leftHeader)
            || !TryRecordExtent(
                parameters: parameters,
                header: left,
                packed: leftHeader,
                footer: out var _,
                next: out var next))
        {
            return false;
        }

        if (next != right)
        {
            return true;
        }

        if (!buffer.TryRead(
                offset: right,
                lane: lane,
                value: out var rightHeader))
        {
            return false;
        }

        var combined = PackSize(
            header: leftHeader,
            size: unchecked(leftHeader + rightHeader + parameters.MergeSizeBias));

        var rightBin = BinFor(
            parameters: parameters,
            offset: right);

        if (rightBin >= (uint)bins.Length
            || !TryRecordExtent(
                parameters: parameters,
                header: left,
                packed: combined,
                footer: out var footer,
                next: out var afterMerge))
        {
            return false;
        }

        var newStart = BinFor(
                parameters: parameters,
                offset: afterMerge)
            == rightBin
                ? afterMerge
                : Empty;

        if ((binWritePhase[index: (int)rightBin] == level && bins[index: (int)rightBin] != newStart)
            || !buffer.TryWritePair(
                header: left,
                footer: footer,
                lane: lane,
                value: combined))
        {
            return false;
        }

        bins[index: (int)rightBin] = newStart;
        binWritePhase[index: (int)rightBin] = level;
        merged = true;

        return true;
    }

    private static bool TryRecordExtent(
        in RawBufferCoalescingParameters parameters,
        uint header,
        uint packed,
        out uint footer,
        out uint next)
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

    private static uint PackSize(
        uint header,
        uint size)
    {
        return (header & FlagsMask) | (size & SizeMask);
    }

    private static uint BinFor(
        in RawBufferCoalescingParameters parameters,
        uint offset)
    {
        return unchecked(offset - parameters.BinOrigin) / parameters.BinBytes;
    }
}
