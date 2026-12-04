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
    public bool Matches(in HeapCompactionBacking other)
    {
        return MatchesPair(HeapStatus, other.HeapStatus) && MatchesPair(HeapMoves, other.HeapMoves) &&
               MatchesPair(StatusMoves, other.StatusMoves);
    }

    private static bool MatchesPair(RawCoalescingBackingProof? expected, RawCoalescingBackingProof? current)
    {
        return expected is null ? current is null : current is not null && expected.Matches(current);
    }
}
