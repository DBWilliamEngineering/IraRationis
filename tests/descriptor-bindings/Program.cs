// /*
//  * @file Program.cs
//  * @path D:\Projects\Emulator\IraRationis\tests\descriptor-bindings\Program.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.Graphics.Descriptors;
using IraRationis.Graphics.Descriptors.Models;

namespace DescriptorBindings.Contracts;

internal static class Program
{
    private static int Main()
    {
        TestCatalog();
        TestCache();
        TestCancellation();

        Console.WriteLine(value: "IRX-R52 CPU contracts passed.");

        return 0;
    }

    private static void TestCatalog()
    {
        var catalog = new DescriptorBindingCatalog(capacity: 2);
        var table = CreateTable(catalog: catalog);

        catalog.Validate(table: table);

        Reject<ArgumentException>(
            action: () => catalog.Validate(
                table: table with
                {
                    Constant = table.Constant with { Offset = 4 }
                }),
            message: "Misaligned CBV");

        Reject<ArgumentException>(
            action: () => catalog.Validate(
                table: table with
                {
                    Input = table.Input with { Length = 0 }
                }),
            message: "Empty SRV");

        Reject<ArgumentException>(
            action: () => catalog.Validate(
                table: table with
                {
                    Input = table.Input with { Offset = ulong.MaxValue }
                }),
            message: "Overflowing range");

        Reject<ArgumentException>(
            action: () => catalog.Validate(
                table: table with
                {
                    Input = table.Input with { Offset = 1020, Length = 8 }
                }),
            message: "Out-of-bounds range");

        Reject<InvalidOperationException>(
            action: () => catalog.Validate(
                table: table with
                {
                    Output = table.Output with { Resource = table.Input.Resource }
                }),
            message: "Read-only resource cannot be UAV");

        Reject<InvalidOperationException>(
            action: () => catalog.Validate(
                table: table with
                {
                    Input = table.Input with { Resource = table.Output.Resource, Offset = 0 }
                }),
            message: "Simultaneous read and write alias");

        Reject<InvalidOperationException>(
            action: () => catalog.Register(
                id: 3,
                length: 4,
                writable: true),
            message: "Bounded registry");

        catalog.Remove(identity: table.Input.Resource);

        var replacement = catalog.Register(
            id: table.Input.Resource.Id,
            length: 1024,
            writable: false);

        Require(
            condition: replacement != table.Input.Resource,
            message: "Resource generation changed");

        Reject<InvalidOperationException>(
            action: () => catalog.Validate(table: table),
            message: "Stale generation refused");

        catalog.Validate(
            table: table with
            {
                Constant = table.Constant with { Resource = replacement },
                Input = table.Input with { Resource = replacement }
            });
    }

    private static void TestCache()
    {
        var catalog = new DescriptorBindingCatalog(capacity: 2);
        var first = CreateTable(catalog: catalog);
        var second = first with { Constant = first.Constant with { Offset = 256 } };
        var third = first with { Input = first.Input with { Offset = 768 } };

        var cache = new DescriptorTableCache(
            catalog: catalog,
            capacity: 2);

        var one = Acquire(
            cache: cache,
            table: first);

        Require(
            condition: one.RequiresMaterialization,
            message: "First table miss");

        Reject<InvalidOperationException>(
            action: () => catalog.Remove(identity: first.Input.Resource),
            message: "Active resource pinned");

        Reject<InvalidOperationException>(
            action: () => cache.MarkSubmitted(
                lease: one,
                fence: 1),
            message: "Unmaterialized table cannot submit");

        cache.MarkMaterialized(lease: one);

        cache.MarkSubmitted(
            lease: one,
            fence: 1);

        Reject<InvalidOperationException>(
            action: () => catalog.Remove(identity: first.Output.Resource),
            message: "In-flight resource pinned");

        var two = Acquire(
            cache: cache,
            table: second);

        Require(
            condition: two.DescriptorOffset != one.DescriptorOffset,
            message: "In-flight descriptors cannot be overwritten");

        cache.MarkMaterialized(lease: two);

        cache.MarkSubmitted(
            lease: two,
            fence: 2);

        Require(
            condition: cache.TryAcquire(table: third) is null,
            message: "Bounded backpressure");

        Reject<InvalidOperationException>(
            action: cache.EnsureIdle,
            message: "In-flight cache not idle");

        Reject<ArgumentOutOfRangeException>(
            action: () => cache.Collect(completedFence: ulong.MaxValue),
            message: "Device removal sentinel");

        Reject<ArgumentOutOfRangeException>(
            action: () => cache.Collect(completedFence: 3),
            message: "Unsubmitted completion");

        cache.Collect(completedFence: 1);

        var hit = Acquire(
            cache: cache,
            table: first);

        Require(
            condition: !hit.RequiresMaterialization && hit.DescriptorOffset == one.DescriptorOffset,
            message: "Immutable table reused");

        Reject<InvalidOperationException>(
            action: () => cache.Cancel(lease: one),
            message: "Stale lease refused");

        Reject<InvalidOperationException>(
            action: () => cache.MarkSubmitted(
                lease: hit,
                fence: 2),
            message: "Nonmonotonic submission");

        cache.MarkSubmitted(
            lease: hit,
            fence: 3);

        cache.Collect(completedFence: 2);

        var eviction = Acquire(
            cache: cache,
            table: third);

        Require(
            condition: eviction.RequiresMaterialization && eviction.DescriptorOffset == two.DescriptorOffset,
            message: "Only completed table is evicted");

        cache.MarkMaterialized(lease: eviction);

        cache.MarkSubmitted(
            lease: eviction,
            fence: 4);

        cache.Collect(completedFence: 4);

        cache.EnsureIdle();

        catalog.Remove(identity: first.Input.Resource);
        catalog.Remove(identity: first.Output.Resource);

        Require(
            condition: cache.Hits == 1 && cache.Misses == 3 && cache.Materializations == 3 && cache.Backpressure == 1,
            message: "Cache counters");

        Reject<ArgumentOutOfRangeException>(
            action: () => cache.Collect(completedFence: 3),
            message: "Regressing completion");
    }

    private static void TestCancellation()
    {
        var catalog = new DescriptorBindingCatalog(capacity: 2);
        var table = CreateTable(catalog: catalog);

        var cache = new DescriptorTableCache(
            catalog: catalog,
            capacity: 1);

        var other = new DescriptorTableCache(
            catalog: catalog,
            capacity: 1);

        var lease = Acquire(
            cache: cache,
            table: table);

        var unrelated = Acquire(
            cache: other,
            table: table);

        Reject<InvalidOperationException>(
            action: () => cache.Cancel(lease: unrelated),
            message: "Foreign lease refused");

        other.Cancel(lease: unrelated);

        cache.Cancel(lease: lease);

        var retry = Acquire(
            cache: cache,
            table: table);

        Require(
            condition: retry.RequiresMaterialization,
            message: "Cancelled unfinished table must be rewritten");

        cache.MarkMaterialized(lease: retry);

        cache.Cancel(lease: retry);

        var ready = Acquire(
            cache: cache,
            table: table);

        Require(
            condition: !ready.RequiresMaterialization,
            message: "Cancelled completed materialization can be reused");

        cache.Cancel(lease: ready);

        catalog.Remove(identity: table.Input.Resource);

        Reject<InvalidOperationException>(
            action: () => cache.TryAcquire(table: table),
            message: "Cache cannot revive stale generation");

        cache.EnsureIdle();
        other.EnsureIdle();
    }

    private static ComputeBufferTable CreateTable(
        DescriptorBindingCatalog catalog)
    {
        var input = catalog.Register(
            id: 1,
            length: 1024,
            writable: false);

        var output = catalog.Register(
            id: 2,
            length: 16,
            writable: true);

        return new ComputeBufferTable(
            Constant: new BufferDescriptor(
                Resource: input,
                Kind: BufferViewKind.Constant,
                Offset: 0,
                Length: 256),
            Input: new BufferDescriptor(
                Resource: input,
                Kind: BufferViewKind.ShaderResource,
                Offset: 512,
                Length: 16),
            Output: new BufferDescriptor(
                Resource: output,
                Kind: BufferViewKind.UnorderedAccess,
                Offset: 0,
                Length: 16));
    }

    private static DescriptorTableCacheLease Acquire(
        DescriptorTableCache cache,
        ComputeBufferTable table)
    {
        return cache.TryAcquire(table: table)
            ?? throw new InvalidOperationException(message: "Expected available descriptor table.");
    }

    private static void Reject<T>(
        Action action,
        string message) where T : Exception
    {
        try
        {
            action();
        }
        catch (Exception exception) when (exception is T)
        {
            return;
        }

        throw new InvalidOperationException(message: $"Expected {typeof(T).Name}: {message}");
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
