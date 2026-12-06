// /*
//  * @file RawBufferCoalescingContracts.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Contracts\RawBufferCoalescingContracts.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file RawBufferCoalescingContracts.cs
 * @description Checks native coalescing phase boundaries, record writes, and alias refusals.
 * @author Damon William
 * @date 2026-12-03
 */

using IraRationis.Shaders.Compute;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class RawBufferCoalescingContracts
{
    private const uint FreeFlags = 0x12000000;

    private const uint Occupied = 0x80000000;

    private const uint Empty = uint.MaxValue;

    private const uint OutsideTheBinPrefix = 0x11223344;

    public static void Run()
    {
        VerifyScan();
        VerifyTree();
        VerifyBinContinuation();
        VerifyBoundsAndOverlap();
        Console.WriteLine(value: "Raw-buffer coalescing scan, multi-level merge, and refusal contracts passed.");
    }

    private static void VerifyScan()
    {
        var parameters = new RawBufferCoalescingParameters(
            SizeShift: 2,
            MergeSizeBias: 2,
            HeaderBytes: 4,
            BinOrigin: 0,
            BinCount: 1,
            BinBytes: 64);

        Span<uint> records = new uint[16];
        records[index: 0] = FreeFlags | 2;
        records[index: 4] = 2;
        records[index: 8] = Occupied | 6;
        Span<uint> bins = [0];
        Span<uint> accesses = stackalloc uint[16];
        Span<ulong> writes = stackalloc ulong[1];

        if (!RawBufferCoalescer.TryApply(
                parameters: parameters,
                records: records,
                bins: bins,
                accesses: accesses,
                writes: writes,
                reason: out var reason)
            || records[index: 0] != (FreeFlags | 6)
            || records[index: 7] != (FreeFlags | 6)
            || records[index: 4] != 2
            || records[index: 8] != (Occupied | 6)
            || bins[index: 0] != 0
            || writes[index: 0] != ((1UL << 7) | 1))
        {
            throw new InvalidOperationException(message: $"Raw coalescing scan output mismatch: {reason}");
        }
    }

    private static void VerifyTree()
    {
        var parameters = new RawBufferCoalescingParameters(
            SizeShift: 2,
            MergeSizeBias: 2,
            HeaderBytes: 4,
            BinOrigin: 0,
            BinCount: 4,
            BinBytes: 16);

        Span<uint> records = new uint[16];
        records[index: 0] = records[index: 4] = records[index: 8] = records[index: 12] = FreeFlags | 2;
        Span<uint> bins = [0, 16, 32, 48, OutsideTheBinPrefix];
        Span<uint> accesses = stackalloc uint[16];
        Span<ulong> writes = stackalloc ulong[1];

        if (!RawBufferCoalescer.TryApply(
                parameters: parameters,
                records: records,
                bins: bins,
                accesses: accesses,
                writes: writes,
                reason: out var reason)
            || records[index: 0] != (FreeFlags | 14)
            || records[index: 15] != (FreeFlags | 14)
            || records[index: 1] != 0
            || !bins.SequenceEqual<uint>(other: [0, Empty, Empty, Empty, OutsideTheBinPrefix]))
        {
            throw new InvalidOperationException(message: $"Raw coalescing hierarchy output mismatch: {reason}");
        }
    }

    private static void VerifyBinContinuation()
    {
        var parameters = new RawBufferCoalescingParameters(
            SizeShift: 2,
            MergeSizeBias: 2,
            HeaderBytes: 4,
            BinOrigin: 0,
            BinCount: 2,
            BinBytes: 32);

        Span<uint> records = new uint[24];
        records[index: 4] = records[index: 8] = FreeFlags | 2;
        records[index: 12] = Occupied | 6;
        Span<uint> bins = [16, 32];
        Span<uint> accesses = stackalloc uint[24];
        Span<ulong> writes = stackalloc ulong[1];

        if (!RawBufferCoalescer.TryApply(
                parameters: parameters,
                records: records,
                bins: bins,
                accesses: accesses,
                writes: writes,
                reason: out var reason)
            || records[index: 4] != (FreeFlags | 6)
            || records[index: 11] != (FreeFlags | 6)
            || records[index: 12] != (Occupied | 6)
            || !bins.SequenceEqual<uint>(other: [16, 48]))
        {
            throw new InvalidOperationException(message: $"Raw coalescing continuation output mismatch: {reason}");
        }
    }

    private static void VerifyBoundsAndOverlap()
    {
        var parameters = new RawBufferCoalescingParameters(
            SizeShift: 2,
            MergeSizeBias: 2,
            HeaderBytes: 4,
            BinOrigin: 0,
            BinCount: 2,
            BinBytes: 16);

        Span<uint> records = new uint[16];
        records[index: 0] = FreeFlags | 2;
        Span<uint> bins = [0, 0];
        Span<uint> accesses = stackalloc uint[16];
        Span<ulong> writes = stackalloc ulong[1];

        if (RawBufferCoalescer.TryApply(
                parameters: parameters,
                records: records,
                bins: bins,
                accesses: accesses,
                writes: writes,
                reason: out var _))
        {
            throw new InvalidOperationException(
                message: "Two lanes were allowed to write the same record in one phase.");
        }

        bins[index: 1] = (uint)(records.Length * sizeof(uint));

        if (RawBufferCoalescer.TryApply(
                parameters: parameters,
                records: records,
                bins: bins,
                accesses: accesses,
                writes: writes,
                reason: out var _))
        {
            throw new InvalidOperationException(message: "A bin pointing beyond its raw view was accepted.");
        }
    }
}
