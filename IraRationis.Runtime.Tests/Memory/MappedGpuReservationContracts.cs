// SPDX-License-Identifier: GPL-3.0-or-later

using IraRationis.Graphics.Resources;
using IraRationis.HLE.Memory;

namespace IraRationis.Runtime.Tests.Memory;

internal static unsafe class MappedGpuReservationContracts
{
    internal static void Run()
    {
        var history = new MappedGpuReservationHistory(8);

        if (!history.ReserveVirtual(0x1000, 32) ||
            !history.ObserveMapping(0x0FF0, 64, 1, 0) ||
            history.AllowsWrite(0x3000, 16, [(1, 16, 16)]) ||
            !history.AllowsWrite(0x3000, 16, [(1, 0, 16)]) ||
            !history.AllowsWrite(0x3000, 16, [(1, 48, 16)]) ||
            !history.AllowsWrite(0x3000, 16, [(2, 16, 16)]) ||
            !history.ObserveMapping(0x1000, 32, 2, 0) ||
            history.AllowsWrite(0x3000, 16, [(2, 0, 16)]) ||
            history.AllowsWrite(0x3000, 16, [(1, 8, 8), (1, 8, 8)]))
        {
            throw new InvalidOperationException("Mapped GPU reservation alias, offset or remap contract failed.");
        }

        var bounded = new MappedGpuReservationHistory(1);

        if (!bounded.ReserveVirtual(0x1000, 16) || !bounded.ObserveMapping(0x1000, 16, 1, 0) ||
            bounded.ObserveMapping(0x1000, 16, 2, 0) || bounded.AllowsWrite(0x3000, 16, [(3, 0, 16)]))
        {
            throw new InvalidOperationException("Mapped GPU reservation capacity must fail closed.");
        }

        var malformed = new MappedGpuReservationHistory(8);

        if (malformed.ObserveMapping(0x1000, 16, 1, ulong.MaxValue - 8) ||
            malformed.AllowsWrite(0x3000, 16, [(2, 0, 16)]))
        {
            throw new InvalidOperationException("Mapped GPU reservation overflow must fail closed.");
        }

        Console.WriteLine("Mapped GPU reservation contracts passed (CPU only).");
    }

    internal static void VerifyLiveMapping(ulong address)
    {
        const ulong page = 64UL << 10;
        var first = address + 32;
        var alias = address + page + 32; // Earlier test remapped this view to the first physical page.
        var snapshot = PhysicalPageModule.CaptureMappedBacking(first, sizeof(uint));
        var aliasSnapshot = PhysicalPageModule.CaptureMappedBacking(alias, sizeof(uint));
        var called = false;

        if (snapshot.IsDefaultOrEmpty || !snapshot.AsSpan().SequenceEqual(aliasSnapshot.AsSpan()) ||
            !PhysicalPageModule.TryUseMappedBufferBacking(first, sizeof(uint), snapshot, () =>
            {
                *(uint*)(nuint)first = 0x12345678;
                called = true;
            }) || !called || *(uint*)(nuint)alias != 0x12345678 ||
            !PhysicalPageModule.RegisterGpuWritablePhysicalBacking(first, sizeof(uint)) ||
            PhysicalPageModule.TryUseMappedBufferBacking(alias, sizeof(uint), aliasSnapshot, null))
        {
            throw new InvalidOperationException("Mapped GPU reservation live mapping lease or alias contract failed.");
        }

        // A late mapping into a reserved virtual range must also mark its physical interval.
        var late = address + 2 * page;
        var source = address + 3 * page + 32;
        var sourceSnapshot = PhysicalPageModule.CaptureMappedBacking(source, sizeof(uint));

        if (sourceSnapshot.IsDefaultOrEmpty || !PhysicalPageModule.RegisterGpuWritablePhysicalBacking(late + 32, sizeof(uint)) ||
            !PhysicalPageModule.MapAlias(late, address + 3 * page, page) ||
            PhysicalPageModule.TryUseMappedBufferBacking(source, sizeof(uint), sourceSnapshot, null))
        {
            throw new InvalidOperationException("Late mapped GPU reservation did not exclude physical aliases.");
        }

        Console.WriteLine("Mapped GPU reservation Windows alias publication contracts passed.");
    }
}
