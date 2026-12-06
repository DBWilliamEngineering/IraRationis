// /*
//  * @file HeapCompactionBacking.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Commands\Models\HeapCompactionBacking.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file HeapCompactionBacking.cs
 * @description Holds independent alias proofs for all pairs of heap compaction destinations.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Graphics.Commands.Models;

internal readonly record struct HeapCompactionBacking(
    RawCoalescingBackingProof? HeapStatus,
    RawCoalescingBackingProof? HeapMoves,
    RawCoalescingBackingProof? StatusMoves)
{
    public bool Matches(
        in HeapCompactionBacking other)
    {
        return MatchesPair(
                expected: HeapStatus,
                current: other.HeapStatus)
            && MatchesPair(
                expected: HeapMoves,
                current: other.HeapMoves)
            && MatchesPair(
                expected: StatusMoves,
                current: other.StatusMoves);
    }

    private static bool MatchesPair(
        RawCoalescingBackingProof? expected,
        RawCoalescingBackingProof? current)
    {
        return expected is null
            ? current is null
            : current is not null && expected.Matches(other: current);
    }
}
