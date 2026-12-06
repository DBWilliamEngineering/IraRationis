// /*
//  * @file MappedGpuReservationContracts.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Memory\MappedGpuReservationContracts.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.Graphics.Resources;
using IraRationis.HLE.Memory;

namespace IraRationis.Runtime.Tests.Memory;

internal static unsafe class MappedGpuReservationContracts
{
    internal static void Run()
    {
        var history = new MappedGpuReservationHistory(capacity: 8);

        if (!history.ReserveVirtual(
                address: 0x1000,
                bytes: 32)
            || !history.ObserveMapping(
                address: 0x0FF0,
                bytes: 64,
                section: 1,
                offset: 0)
            || history.AllowsWrite(
                address: 0x3000,
                bytes: 16,
                runs: [(1, 16, 16)])
            || !history.AllowsWrite(
                address: 0x3000,
                bytes: 16,
                runs: [(1, 0, 16)])
            || !history.AllowsWrite(
                address: 0x3000,
                bytes: 16,
                runs: [(1, 48, 16)])
            || !history.AllowsWrite(
                address: 0x3000,
                bytes: 16,
                runs: [(2, 16, 16)])
            || !history.ObserveMapping(
                address: 0x1000,
                bytes: 32,
                section: 2,
                offset: 0)
            || history.AllowsWrite(
                address: 0x3000,
                bytes: 16,
                runs: [(2, 0, 16)])
            || history.AllowsWrite(
                address: 0x3000,
                bytes: 16,
                runs: [(1, 8, 8), (1, 8, 8)]))
        {
            throw new InvalidOperationException(
                message: "Mapped GPU reservation alias, offset or remap contract failed.");
        }

        var bounded = new MappedGpuReservationHistory(capacity: 1);

        if (!bounded.ReserveVirtual(
                address: 0x1000,
                bytes: 16)
            || !bounded.ObserveMapping(
                address: 0x1000,
                bytes: 16,
                section: 1,
                offset: 0)
            || bounded.ObserveMapping(
                address: 0x1000,
                bytes: 16,
                section: 2,
                offset: 0)
            || bounded.AllowsWrite(
                address: 0x3000,
                bytes: 16,
                runs: [(3, 0, 16)]))
        {
            throw new InvalidOperationException(message: "Mapped GPU reservation capacity must fail closed.");
        }

        var malformed = new MappedGpuReservationHistory(capacity: 8);

        if (malformed.ObserveMapping(
                address: 0x1000,
                bytes: 16,
                section: 1,
                offset: ulong.MaxValue - 8)
            || malformed.AllowsWrite(
                address: 0x3000,
                bytes: 16,
                runs: [(2, 0, 16)]))
        {
            throw new InvalidOperationException(message: "Mapped GPU reservation overflow must fail closed.");
        }

        Console.WriteLine(value: "Mapped GPU reservation contracts passed (CPU only).");
    }

    internal static void VerifyLiveMapping(
        ulong address)
    {
        const ulong page = 64UL << 10;
        var first = address + 32;
        var alias = address + page + 32; // Earlier test remapped this view to the first physical page.

        var snapshot = PhysicalPageModule.CaptureMappedBacking(
            address: first,
            size: sizeof(uint));

        var aliasSnapshot = PhysicalPageModule.CaptureMappedBacking(
            address: alias,
            size: sizeof(uint));

        var called = false;

        if (snapshot.IsDefaultOrEmpty
            || !snapshot
                .AsSpan()
                .SequenceEqual(other: aliasSnapshot.AsSpan())
            || !PhysicalPageModule.TryUseMappedBufferBacking(
                address: first,
                bytes: sizeof(uint),
                expected: snapshot,
                publish: () =>
                {
                    *(uint*)(nuint)first = 0x12345678;
                    called = true;
                })
            || !called
            || *(uint*)(nuint)alias != 0x12345678
            || !PhysicalPageModule.RegisterGpuWritablePhysicalBacking(
                address: first,
                bytes: sizeof(uint))
            || PhysicalPageModule.TryUseMappedBufferBacking(
                address: alias,
                bytes: sizeof(uint),
                expected: aliasSnapshot,
                publish: null))
        {
            throw new InvalidOperationException(
                message: "Mapped GPU reservation live mapping lease or alias contract failed.");
        }

        // A late mapping into a reserved virtual range must also mark its physical interval.
        var late = address + 2 * page;
        var source = address + 3 * page + 32;

        var sourceSnapshot = PhysicalPageModule.CaptureMappedBacking(
            address: source,
            size: sizeof(uint));

        if (sourceSnapshot.IsDefaultOrEmpty
            || !PhysicalPageModule.RegisterGpuWritablePhysicalBacking(
                address: late + 32,
                bytes: sizeof(uint))
            || !PhysicalPageModule.MapAlias(
                destination: late,
                source: address + 3 * page,
                size: page)
            || PhysicalPageModule.TryUseMappedBufferBacking(
                address: source,
                bytes: sizeof(uint),
                expected: sourceSnapshot,
                publish: null))
        {
            throw new InvalidOperationException(
                message: "Late mapped GPU reservation did not exclude physical aliases.");
        }

        Console.WriteLine(value: "Mapped GPU reservation Windows alias publication contracts passed.");
    }
}
