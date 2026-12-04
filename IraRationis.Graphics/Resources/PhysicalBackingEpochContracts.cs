// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Immutable;
using Run = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.Resources;

internal static class PhysicalBackingEpochContracts
{
    internal static void Verify()
    {
        const ulong page = 64UL << 10;
        var index = new PhysicalBackingEpochIndex(8, 4);
        ImmutableArray<Run> source = [(1, page - 16, 32)];
        ImmutableArray<Run> split = [(1, page - 16, 16), (1, page, 16)];
        ImmutableArray<Run> reordered = [(1, page, 16), (1, page - 16, 16)];
        ImmutableArray<Run> otherSection = [(2, page, 16)];
        ImmutableArray<Run> otherPage = [(1, 3 * page, 16)];
        ImmutableArray<Run> samePage = [(1, page + 32, 16)];
        var ticket = index.Capture(source, 32);

        if (ticket == null || !index.IsCurrent(ticket, split, 32) ||
            index.IsCurrent(ticket, reordered, 32) ||
            new PhysicalBackingEpochIndex(8, 4).IsCurrent(ticket, source, 32) ||
            !index.TryInvalidate(otherSection, 16) || !index.TryInvalidate(otherPage, 16) ||
            !index.IsCurrent(ticket, source, 32) || !index.TryInvalidate(samePage, 16) ||
            index.IsCurrent(ticket, source, 32))
        {
            throw new InvalidOperationException("Physical epoch identity or page invalidation failed.");
        }

        var fresh = index.Capture(source, 32);

        if (fresh == null || !index.IsCurrent(fresh, source, 32) ||
            index.Capture([(1, ulong.MaxValue, 2)], 2) != null ||
            index.Capture([(1, 0, 5 * page)], 5 * page) != null ||
            index.Capture([(1, 0, 16), (1, 8, 16)], 32) != null)
        {
            throw new InvalidOperationException("Physical epoch bounded capture failed.");
        }

        var bounded = new PhysicalBackingEpochIndex(2, 2);
        var before = bounded.Capture(source, 32);

        if (before == null || !bounded.TryInvalidate([(1, 0, 2 * page)], 2 * page) ||
            bounded.TryInvalidate([(2, 0, page)], page) || bounded.IsCurrent(before, source, 32) ||
            bounded.Capture(source, 32) != null || bounded.TryInvalidate(source, 32))
        {
            throw new InvalidOperationException("Physical epoch exhaustion did not fail closed.");
        }

        var malformed = new PhysicalBackingEpochIndex(8, 4);
        var prior = malformed.Capture(source, 32);

        if (prior == null || malformed.TryInvalidate([(1, ulong.MaxValue, 2)], 2) ||
            malformed.IsCurrent(prior, source, 32))
        {
            throw new InvalidOperationException("Physical epoch invalid mutation did not invalidate all tickets.");
        }

        Console.WriteLine("[graphics-probe] Physical backing epoch identity, alias invalidation and bounded failure contracts passed (CPU only).");
    }
}
