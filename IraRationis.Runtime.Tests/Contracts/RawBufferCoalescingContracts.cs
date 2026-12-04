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
        Console.WriteLine("Raw-buffer coalescing scan, multi-level merge, and refusal contracts passed.");
    }

    private static void VerifyScan()
    {
        var parameters = new RawBufferCoalescingParameters(2, 2, 4, 0, 1, 64);
        Span<uint> records = new uint[16];
        records[0] = FreeFlags | 2;
        records[4] = 2;
        records[8] = Occupied | 6;
        Span<uint> bins = [0];
        Span<uint> accesses = stackalloc uint[16];
        Span<ulong> writes = stackalloc ulong[1];

        if (!RawBufferCoalescer.TryApply(parameters, records, bins, accesses, writes, out var reason) ||
            records[0] != (FreeFlags | 6) || records[7] != (FreeFlags | 6) || records[4] != 2 ||
            records[8] != (Occupied | 6) || bins[0] != 0 || writes[0] != ((1UL << 7) | 1))
        {
            throw new InvalidOperationException($"Raw coalescing scan output mismatch: {reason}");
        }
    }

    private static void VerifyTree()
    {
        var parameters = new RawBufferCoalescingParameters(2, 2, 4, 0, 4, 16);
        Span<uint> records = new uint[16];
        records[0] = records[4] = records[8] = records[12] = FreeFlags | 2;
        Span<uint> bins = [0, 16, 32, 48, OutsideTheBinPrefix];
        Span<uint> accesses = stackalloc uint[16];
        Span<ulong> writes = stackalloc ulong[1];

        if (!RawBufferCoalescer.TryApply(parameters, records, bins, accesses, writes, out var reason) ||
            records[0] != (FreeFlags | 14) || records[15] != (FreeFlags | 14) || records[1] != 0 ||
            !bins.SequenceEqual<uint>([0, Empty, Empty, Empty, OutsideTheBinPrefix]))
        {
            throw new InvalidOperationException($"Raw coalescing hierarchy output mismatch: {reason}");
        }
    }

    private static void VerifyBinContinuation()
    {
        var parameters = new RawBufferCoalescingParameters(2, 2, 4, 0, 2, 32);
        Span<uint> records = new uint[24];
        records[4] = records[8] = FreeFlags | 2;
        records[12] = Occupied | 6;
        Span<uint> bins = [16, 32];
        Span<uint> accesses = stackalloc uint[24];
        Span<ulong> writes = stackalloc ulong[1];

        if (!RawBufferCoalescer.TryApply(parameters, records, bins, accesses, writes, out var reason) ||
            records[4] != (FreeFlags | 6) || records[11] != (FreeFlags | 6) ||
            records[12] != (Occupied | 6) || !bins.SequenceEqual<uint>([16, 48]))
        {
            throw new InvalidOperationException($"Raw coalescing continuation output mismatch: {reason}");
        }
    }

    private static void VerifyBoundsAndOverlap()
    {
        var parameters = new RawBufferCoalescingParameters(2, 2, 4, 0, 2, 16);
        Span<uint> records = new uint[16];
        records[0] = FreeFlags | 2;
        Span<uint> bins = [0, 0];
        Span<uint> accesses = stackalloc uint[16];
        Span<ulong> writes = stackalloc ulong[1];

        if (RawBufferCoalescer.TryApply(parameters, records, bins, accesses, writes, out _))
        {
            throw new InvalidOperationException("Two lanes were allowed to write the same record in one phase.");
        }

        bins[1] = (uint)(records.Length * sizeof(uint));

        if (RawBufferCoalescer.TryApply(parameters, records, bins, accesses, writes, out _))
        {
            throw new InvalidOperationException("A bin pointing beyond its raw view was accepted.");
        }
    }
}
