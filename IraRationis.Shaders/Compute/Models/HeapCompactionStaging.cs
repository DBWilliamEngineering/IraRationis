/*
 * @file HeapCompactionStaging.cs
 * @description Lays out deferred heap compaction buffers and constants in one staging allocation.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Shaders.Compute.Models;

public readonly record struct HeapCompactionStaging(int HeapWords, int StatusWords, int MoveWords)
{
    internal const int BitsPerWriteMask = sizeof(ulong) * 8;

    public int StatusStart
    {
        get
        {
            return MaskAligned(HeapWords);
        }
    }

    public int MoveStart
    {
        get
        {
            return StatusStart + MaskAligned(StatusWords);
        }
    }

    public int ConstantStart
    {
        get
        {
            return MoveStart + MaskAligned(MoveWords);
        }
    }

    public int WordCount
    {
        get
        {
            return ConstantStart + HeapCompactionProgram.ConstantBytes / sizeof(uint);
        }
    }

    public int WriteMaskCount
    {
        get
        {
            return ConstantStart / BitsPerWriteMask;
        }
    }

    private static int MaskAligned(int words)
    {
        return (words + BitsPerWriteMask - 1) & ~(BitsPerWriteMask - 1);
    }
}
