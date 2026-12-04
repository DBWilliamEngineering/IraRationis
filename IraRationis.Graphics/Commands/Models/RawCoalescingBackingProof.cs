/*
 * @file RawCoalescingBackingProof.cs
 * @description Records the actual mapped or private backing intervals for a raw UAV pair.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Collections.Immutable;

namespace IraRationis.Graphics.Commands.Models;

internal sealed record RawCoalescingBackingProof(
    string RecordKind,
    ImmutableArray<(ulong SectionId, ulong ByteOffset, ulong ByteLength)> RecordRuns,
    string BinKind,
    ImmutableArray<(ulong SectionId, ulong ByteOffset, ulong ByteLength)> BinRuns)
{
    public bool Matches(RawCoalescingBackingProof other)
    {
        return RecordKind == other.RecordKind && BinKind == other.BinKind &&
               RecordRuns.AsSpan().SequenceEqual(other.RecordRuns.AsSpan()) &&
               BinRuns.AsSpan().SequenceEqual(other.BinRuns.AsSpan());
    }
}
