// /*
//  * @file MappedViewIndexTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Memory\MappedViewIndexTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.HLE.Memory;

namespace IraRationis.Runtime.Tests.Memory;

internal static class MappedViewIndexTests
{
    public static void Run()
    {
        TestBoundaries();
        TestSnapshotOwnership();
        TestRandomizedRanges();
        TestFragmentedAddressSpace();
    }

    private static void TestBoundaries()
    {
        var index = new MappedViewIndex<object>();
        var first = new object();
        var adjacent = new object();
        var last = new object();

        Require(
            condition: !index.TryGetContaining(
                address: 0,
                view: out var _),
            message: "Empty index lookup");

        Require(
            condition: index.SnapshotOverlaps(
                    address: 0,
                    size: 1)
                .Length
            == 0,
            message: "Empty index snapshot");

        index.Add(
            address: 0,
            size: 10,
            value: first);

        index.Add(
            address: 10,
            size: 5,
            value: adjacent);

        index.Add(
            address: ulong.MaxValue - 10,
            size: 10,
            value: last);

        Require(
            condition: index.TryGetContaining(
                address: 0,
                view: out var found)
            && ReferenceEquals(
                objA: found.Value,
                objB: first),
            message: "Zero address");

        Require(
            condition: index.TryGetContaining(
                address: 9,
                view: out found)
            && ReferenceEquals(
                objA: found.Value,
                objB: first),
            message: "Last included byte");

        Require(
            condition: index.TryGetContaining(
                address: 10,
                view: out found)
            && ReferenceEquals(
                objA: found.Value,
                objB: adjacent),
            message: "Adjacent view");

        Require(
            condition: !index.TryGetContaining(
                address: 15,
                view: out var _),
            message: "Exclusive upper bound");

        Require(
            condition: !index.TryGetContaining(
                address: ulong.MaxValue,
                view: out var _),
            message: "Maximum address excluded");

        Require(
            condition: index.SnapshotOverlaps(
                    address: 10,
                    size: 5)
                .Length
            == 1,
            message: "Touching view excluded");

        Require(
            condition: index.SnapshotOverlaps(
                    address: 9,
                    size: 2)
                .Length
            == 2,
            message: "Predecessor and next view overlap");

        Require(
            condition: index
                .SnapshotOverlaps(
                    address: ulong.MaxValue - 1,
                    size: 1)
                .Single()
                .Value
            == last,
            message: "High address overlap");

        Require(
            condition: index.SnapshotOverlaps(
                    address: ulong.MaxValue,
                    size: 0)
                .Length
            == 0,
            message: "Empty high address range");

        RequireRejected(
            action: () => index.Add(
                address: 5,
                size: 1,
                value: new object()),
            message: "Contained insertion");

        RequireRejected(
            action: () => index.Add(
                address: 0,
                size: 1,
                value: new object()),
            message: "Duplicate insertion");

        RequireRejected(
            action: () => index.Add(
                address: 20,
                size: ulong.MaxValue,
                value: new object()),
            message: "Insertion overflow");

        RequireRejected(
            action: () => index.Add(
                address: 20,
                size: 0,
                value: new object()),
            message: "Empty insertion");

        RequireRejected(
            action: () => index.SnapshotOverlaps(
                address: ulong.MaxValue,
                size: 1),
            message: "Query overflow");

        var gapIndex = new MappedViewIndex<object>();

        gapIndex.Add(
            address: 100,
            size: 10,
            value: first);

        RequireRejected(
            action: () => gapIndex.Add(
                address: 90,
                size: 30,
                value: adjacent),
            message: "Insertion covering successor");

        Require(
            condition: gapIndex.SnapshotOverlaps(
                    address: 0,
                    size: 100)
                .Length
            == 0,
            message: "View at query end excluded");
    }

    private static void TestSnapshotOwnership()
    {
        var index = new MappedViewIndex<object>();
        var original = new object();

        index.Add(
            address: 100,
            size: 100,
            value: original);

        var snapshot = index.SnapshotOverlaps(
            address: 120,
            size: 30);

        Require(
            condition: index.Remove(address: 100),
            message: "Remove existing view");

        Require(
            condition: !index.Remove(address: 100),
            message: "Remove absent view");

        index.Add(
            address: 100,
            size: 20,
            value: original);

        index.Add(
            address: 150,
            size: 50,
            value: original);

        Require(
            condition: snapshot.Length == 1
            && snapshot[0].Key == 100
            && ReferenceEquals(
                objA: snapshot[0].Value,
                objB: original),
            message: "Snapshot retains original value across remove and split");

        Require(
            condition: index.SnapshotOverlaps(
                    address: 120,
                    size: 30)
                .Length
            == 0,
            message: "Split leaves requested gap");

        Require(
            condition: index.TryGetContaining(
                address: 119,
                view: out var _)
            && index.TryGetContaining(
                address: 150,
                view: out var _),
            message: "Split retains both sides");
    }

    private static void TestRandomizedRanges()
    {
        var random = new Random(Seed: 7331);
        var index = new MappedViewIndex<object>();
        var reference = new Dictionary<ulong, (ulong Size, object Value)>();

        for (var iteration = 0; iteration < 4000; iteration++)
        {
            var address = (ulong)random.Next(maxValue: 512) * 64;

            var size = (ulong)random.Next(
                    minValue: 1,
                    maxValue: 5)
                * 64;

            if (random.Next(maxValue: 3) == 0)
            {
                Require(
                    condition: index.Remove(address: address) == reference.Remove(key: address),
                    message: "Random removal agrees with model");
            }
            else if (!reference.Any(
                         predicate: pair => pair.Key < address + size && pair.Key + pair.Value.Size > address))
            {
                var value = new object();

                index.Add(
                    address: address,
                    size: size,
                    value: value);

                reference.Add(
                    key: address,
                    value: (size, value));
            }

            var queryAddress = (ulong)random.Next(maxValue: 32768);
            var querySize = (ulong)random.Next(maxValue: 1024);

            var expected = reference
                .Where(
                    predicate: pair => querySize != 0
                        && pair.Key < queryAddress + querySize
                        && pair.Key + pair.Value.Size > queryAddress)
                .OrderBy(keySelector: pair => pair.Key)
                .ToArray();

            var actual = index.SnapshotOverlaps(
                address: queryAddress,
                size: querySize);

            Require(
                condition: actual.Length == expected.Length,
                message: "Random overlap count agrees with linear model");

            for (var match = 0; match < expected.Length; match++)
            {
                Require(
                    condition: actual[match].Key == expected[match].Key
                    && ReferenceEquals(
                        objA: actual[match].Value,
                        objB: expected[match].Value.Value),
                    message: "Random overlap identity and ordering agree with linear model");
            }

            var containing = reference
                .Where(
                    predicate: pair => pair.Key <= queryAddress
                        && queryAddress - pair.Key < pair.Value.Size)
                .ToArray();

            var found = index.TryGetContaining(
                address: queryAddress,
                view: out var view);

            Require(
                condition: found == (containing.Length == 1),
                message: "Random containment agrees with linear model");

            if (found)
            {
                Require(
                    condition: view.Key == containing[0].Key
                    && ReferenceEquals(
                        objA: view.Value,
                        objB: containing[0].Value.Value),
                    message: "Random containing view identity");
            }
        }
    }

    private static void TestFragmentedAddressSpace()
    {
        var index = new MappedViewIndex<object>();
        var value = new object();
        const ulong pageSize = 65536;

        for (var page = 0; page < 8192; page++)
        {
            index.Add(
                address: (ulong)page * pageSize * 2,
                size: pageSize,
                value: value);
        }

        var address = 8190 * pageSize * 2;

        var overlaps = index.SnapshotOverlaps(
            address: address + pageSize - 1,
            size: pageSize + 2);

        Require(
            condition: overlaps.Length == 2 && overlaps[0].Key == address && overlaps[1].Key == address + pageSize * 2,
            message: "Sparse high-address query returns only intersecting views");

        Require(
            condition: !index.TryGetContaining(
                address: address + pageSize,
                view: out var _),
            message: "Sparse gap is unmapped");
    }

    private static void RequireRejected(
        Action action,
        string message)
    {
        try
        {
            action();
        }
        catch (ArgumentException)
        {
            return;
        }

        throw new InvalidOperationException(message: message);
    }

    private static void Require(
        bool condition,
        string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: message);
        }
    }
}
