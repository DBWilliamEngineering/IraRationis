// /*
//  * @file PhysicalBackingEpochContracts.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\PhysicalBackingEpochContracts.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Collections.Immutable;
using Run = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.Resources;

internal static class PhysicalBackingEpochContracts
{
    internal static void Verify()
    {
        const ulong page = 64UL << 10;

        var index = new PhysicalBackingEpochIndex(
            maximumPages: 8,
            maximumTicketPages: 4);

        ImmutableArray<Run> source = [(1, page - 16, 32)];
        ImmutableArray<Run> split = [(1, page - 16, 16), (1, page, 16)];
        ImmutableArray<Run> reordered = [(1, page, 16), (1, page - 16, 16)];
        ImmutableArray<Run> otherSection = [(2, page, 16)];
        ImmutableArray<Run> otherPage = [(1, 3 * page, 16)];
        ImmutableArray<Run> samePage = [(1, page + 32, 16)];

        var ticket = index.Capture(
            runs: source,
            bytes: 32);

        if (ticket == null
            || !index.IsCurrent(
                ticket: ticket,
                runs: split,
                bytes: 32)
            || index.IsCurrent(
                ticket: ticket,
                runs: reordered,
                bytes: 32)
            || new PhysicalBackingEpochIndex(
                maximumPages: 8,
                maximumTicketPages: 4).IsCurrent(
                ticket: ticket,
                runs: source,
                bytes: 32)
            || !index.TryInvalidate(
                runs: otherSection,
                bytes: 16)
            || !index.TryInvalidate(
                runs: otherPage,
                bytes: 16)
            || !index.IsCurrent(
                ticket: ticket,
                runs: source,
                bytes: 32)
            || !index.TryInvalidate(
                runs: samePage,
                bytes: 16)
            || index.IsCurrent(
                ticket: ticket,
                runs: source,
                bytes: 32))
        {
            throw new InvalidOperationException(message: "Physical epoch identity or page invalidation failed.");
        }

        var fresh = index.Capture(
            runs: source,
            bytes: 32);

        if (fresh == null
            || !index.IsCurrent(
                ticket: fresh,
                runs: source,
                bytes: 32)
            || index.Capture(
                runs: [(1, ulong.MaxValue, 2)],
                bytes: 2)
            != null
            || index.Capture(
                runs: [(1, 0, 5 * page)],
                bytes: 5 * page)
            != null
            || index.Capture(
                runs: [(1, 0, 16), (1, 8, 16)],
                bytes: 32)
            != null)
        {
            throw new InvalidOperationException(message: "Physical epoch bounded capture failed.");
        }

        var bounded = new PhysicalBackingEpochIndex(
            maximumPages: 2,
            maximumTicketPages: 2);

        var before = bounded.Capture(
            runs: source,
            bytes: 32);

        if (before == null
            || !bounded.TryInvalidate(
                runs: [(1, 0, 2 * page)],
                bytes: 2 * page)
            || bounded.TryInvalidate(
                runs: [(2, 0, page)],
                bytes: page)
            || bounded.IsCurrent(
                ticket: before,
                runs: source,
                bytes: 32)
            || bounded.Capture(
                runs: source,
                bytes: 32)
            != null
            || bounded.TryInvalidate(
                runs: source,
                bytes: 32))
        {
            throw new InvalidOperationException(message: "Physical epoch exhaustion did not fail closed.");
        }

        var malformed = new PhysicalBackingEpochIndex(
            maximumPages: 8,
            maximumTicketPages: 4);

        var prior = malformed.Capture(
            runs: source,
            bytes: 32);

        if (prior == null
            || malformed.TryInvalidate(
                runs: [(1, ulong.MaxValue, 2)],
                bytes: 2)
            || malformed.IsCurrent(
                ticket: prior,
                runs: source,
                bytes: 32))
        {
            throw new InvalidOperationException(
                message: "Physical epoch invalid mutation did not invalidate all tickets.");
        }

        Console.WriteLine(
            value:
            "[graphics-probe] Physical backing epoch identity, alias invalidation and bounded failure contracts passed (CPU only).");
    }
}
