/*
 * @file GuestBufferRange.cs
 * @description Bounds a descriptor's element range within the guest allocation's byte extent.
 * @author Damon William
 * @date 2026-12-04
 */

namespace IraRationis.Graphics.Resources.Models;

internal readonly record struct GuestBufferRange(ulong Start, ulong Bytes)
{
    internal ulong End
    {
        get
        {
            return Start + Bytes;
        }
    }

    internal static bool TryCreate(ulong address, ulong allocationBytes, ulong firstElement, uint elements,
        uint elementBytes, out GuestBufferRange range)
    {
        range = default;

        if (elements == 0 || elementBytes == 0 || address == 0 || address > (ulong)nint.MaxValue ||
            allocationBytes > (ulong)nint.MaxValue - address)
        {
            return false;
        }

        var bytes = (ulong)elements * elementBytes;

        if (bytes > allocationBytes || firstElement > (allocationBytes - bytes) / elementBytes)
        {
            return false;
        }

        range = new GuestBufferRange(address + firstElement * elementBytes, bytes);

        return true;
    }

    internal bool Overlaps(GuestBufferRange other)
    {
        return Start < other.End && other.Start < End;
    }
}
