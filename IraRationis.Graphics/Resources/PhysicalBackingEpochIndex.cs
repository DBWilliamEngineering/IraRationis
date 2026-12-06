// /*
//  * @file PhysicalBackingEpochIndex.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\PhysicalBackingEpochIndex.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Collections.Immutable;
using IraRationis.Graphics.Diagnostics.Models;
using Run = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.Resources;

/// <summary>
///     Bounded physical-page mutation index. A ticket proves only that no recorded mutation
///     affected its physical pages since capture; it never proves initialized content,
///     mapping lifetime, GPU completion or ownership. Callers must establish those separately.
///     All mutation sources must participate before this is used for live authority decisions.
/// </summary>
internal sealed class PhysicalBackingEpochIndex
{
    private const ulong PageBytes = 64UL << 10;

    private readonly Dictionary<(ulong Section, ulong Page), ulong> _epochs = new();

    private readonly Lock _gate = new();

    private readonly int _maximumPages;

    private readonly int _maximumTicketPages;

    private bool _complete = true;

    private ulong _sequence;

    internal PhysicalBackingEpochIndex(
        int maximumPages,
        int maximumTicketPages)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: maximumPages);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: maximumTicketPages);

        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            value: maximumTicketPages,
            other: maximumPages);

        _maximumPages = maximumPages;
        _maximumTicketPages = maximumTicketPages;
    }

    // If an observed mutation cannot be represented, permanently fail closed. No
    // eviction or silent reset: either would allow an old ticket to appear current.
    internal bool TryInvalidate(
        ImmutableArray<Run> runs,
        ulong bytes)
    {
        lock (_gate)
        {
            if (!_complete)
            {
                return false;
            }

            _complete = false;

            if (_sequence == ulong.MaxValue
                || !TryCollectPages(
                    runs: runs,
                    bytes: bytes,
                    limit: _maximumPages,
                    pages: out var pages))
            {
                return false;
            }

            var newPages = 0;

            foreach (var page in pages)
            {
                if (!_epochs.ContainsKey(key: page))
                {
                    newPages++;
                }
            }

            if (newPages > _maximumPages - _epochs.Count)
            {
                return false;
            }

            var epoch = ++_sequence;

            foreach (var page in pages)
            {
                _epochs[key: page] = epoch;
            }

            _complete = true;

            return true;
        }
    }

    internal PhysicalBackingEpochTicket? Capture(
        ImmutableArray<Run> runs,
        ulong bytes)
    {
        lock (_gate)
        {
            if (!_complete
                || !TryCollectPages(
                    runs: runs,
                    bytes: bytes,
                    limit: _maximumTicketPages,
                    pages: out var pages))
            {
                return null;
            }

            var stamps = ImmutableArray.CreateBuilder<(ulong Section, ulong Page, ulong Epoch)>(
                initialCapacity: pages.Count);

            foreach (var page in pages)
            {
                stamps.Add(item: (page.Section, page.Page, _epochs.GetValueOrDefault(key: page)));
            }

            return new PhysicalBackingEpochTicket(
                Owner: this,
                Runs: runs,
                Bytes: bytes,
                Stamps: stamps.MoveToImmutable());
        }
    }

    internal bool IsCurrent(
        PhysicalBackingEpochTicket ticket,
        ImmutableArray<Run> runs,
        ulong bytes)
    {
        if (!ReferenceEquals(
                objA: ticket.Owner,
                objB: this)
            || ticket.Bytes != bytes
            || runs.IsDefaultOrEmpty
            || runs.Length > _maximumTicketPages
            || PhysicalBackingRanges.Compare(
                first: ticket.Runs,
                second: runs)
            != TextureBackingMatch.Exact)
        {
            return false;
        }

        lock (_gate)
        {
            if (!_complete)
            {
                return false;
            }

            foreach (var stamp in ticket.Stamps)
            {
                if (_epochs.GetValueOrDefault(key: (stamp.Section, stamp.Page)) != stamp.Epoch)
                {
                    return false;
                }
            }

            return true;
        }
    }

    private static bool TryCollectPages(
        ImmutableArray<Run> runs,
        ulong bytes,
        int limit,
        out HashSet<(ulong Section, ulong Page)> pages)
    {
        pages = new HashSet<(ulong Section, ulong Page)>();

        // Bound the number of input fragments as well as distinct pages; Covers
        // validates exact size, arithmetic and physical self-overlap.
        if (runs.IsDefaultOrEmpty
            || runs.Length > limit
            || !PhysicalBackingRanges.Covers(
                runs: runs,
                bytes: bytes))
        {
            return false;
        }

        ulong visits = 0;

        foreach (var run in runs)
        {
            var first = run.ByteOffset / PageBytes;
            var last = (run.ByteOffset + run.ByteLength - 1) / PageBytes;
            var count = last - first + 1;

            // Fragmentation may revisit a page; cap total work, not just distinct keys.
            if (count > (ulong)limit - visits)
            {
                return false;
            }

            visits += count;

            for (var page = first; page <= last; page++)
            {
                _ = pages.Add(item: (run.SectionId, page));
            }
        }

        return true;
    }
}
