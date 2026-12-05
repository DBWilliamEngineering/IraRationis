// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using IraRationis.Graphics.Resources.Models;
using IraRationis.HLE.Memory;
using IraRationis.HLE.Memory.Models;
using IraRationis.HLE.Runtime;

namespace IraRationis.Runtime.Tests.Memory;

internal static unsafe partial class PhysicalPageTests
{
    private const int PageSize = 65536;
    private const int ReservationPages = 8;
    private const ulong BackingSnapshotOffset = 19;
    private const ulong BackingSnapshotLength = PageSize + 37;
    private const uint ReadOnlyPageProtection = 0x02;

    public static void Run()
    {
        MappedGpuReservationContracts.Run();
        TextureGpuReservationContracts.Run();

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var registry = new HleRegistry([PhysicalPageModule.Create()]);

        nuint Export(string name)
        {
            return registry.Lookup("xmem.dll", name)
                   ?? throw new InvalidOperationException($"Missing physical page export {name}.");
        }

        var allocate = (delegate* unmanaged[Stdcall]<ulong, nuint*, nuint*, int>)Export("XMemAllocatePhysicalPages");
        var free = (delegate* unmanaged[Stdcall]<nuint, nuint*, int>)Export("XMemFreePhysicalPages");
        var map = (delegate* unmanaged[Stdcall]<nint, nuint, nuint*, nint>)Export("XMemMapPhysicalPages");
        var scatter = (delegate* unmanaged[Stdcall]<nint*, nuint, nuint*, int>)Export("XMemMapPhysicalPagesScatter");
        var reservation = VirtualAlloc2(-1, 0, ReservationPages * PageSize, 0x42000, 1, 0, 0);

        Require(reservation != 0, "Reserve physical mapping placeholders");

        var pages = stackalloc nuint[4];
        var allocated = false;
        var completed = false;
        nuint count = 4;

        try
        {
            Require(allocate(0, &count, pages) != 0 && count == 4, "Allocate physical pages");
            allocated = true;

            Require(map(reservation, count, pages) == reservation, "Map contiguous physical pages");

            for (var page = 0; page < 4; page++)
            {
                *(int*)(reservation + page * PageSize) = (page + 1) * 10;
            }

            VerifyLatePagePublication(reservation, pages);

            var address = (ulong)(nuint)reservation;

            Require(PhysicalPageModule.MapAlias(address + 4 * PageSize, address + PageSize, 2 * PageSize),
                "Alias interior portion of contiguous view");
            Require(*(int*)(reservation + 4 * PageSize) == 20 && *(int*)(reservation + 5 * PageSize) == 30,
                "Alias preserves physical offsets");

            *(int*)(reservation + 4 * PageSize) = 21;

            Require(*(int*)(reservation + PageSize) == 21, "Alias shares backing storage");

            var sourceSlice = address + PageSize + BackingSnapshotOffset;
            var aliasSlice = address + 4 * PageSize + BackingSnapshotOffset;
            var sourceBacking = PhysicalPageModule.CaptureMappedBacking(sourceSlice, BackingSnapshotLength);
            var aliasBacking = PhysicalPageModule.CaptureMappedBacking(aliasSlice, BackingSnapshotLength);

            Require(!sourceBacking.IsDefault && sourceBacking.Length == 1 &&
                    sourceBacking[0].ByteOffset == PageSize + BackingSnapshotOffset &&
                    sourceBacking[0].ByteLength == BackingSnapshotLength &&
                    sourceBacking.AsSpan().SequenceEqual(aliasBacking.AsSpan()),
                "Byte-exact mapped backing matches across virtual aliases");

            var (pairedSource, pairedAlias) = PhysicalPageModule.DescribeMappedBackingPair(sourceSlice,
                BackingSnapshotLength, aliasSlice, BackingSnapshotLength);
            Require(pairedSource.Status == "complete" && pairedAlias.Status == "complete" &&
                    pairedSource.Runs.AsSpan().SequenceEqual(pairedAlias.Runs.AsSpan()),
                "Paired snapshot captures exact alias identities in one transaction");
            var (firstPage, lastPage) = PhysicalPageModule.DescribeMappedBackingPair(address, PageSize,
                address + 3 * PageSize, PageSize);
            Require(firstPage.Status == "complete" && lastPage.Status == "complete" &&
                    firstPage.Runs[0].SectionId == lastPage.Runs[0].SectionId &&
                    firstPage.Runs[0].ByteOffset + firstPage.Runs[0].ByteLength <= lastPage.Runs[0].ByteOffset,
                "Paired snapshot identifies disjoint byte ranges in one physical section");
            var (invalidSource, invalidDestination) = PhysicalPageModule.DescribeMappedBackingPair(0, PageSize,
                address, PageSize);
            Require(invalidSource.Status == "invalid-range" && invalidDestination.Status == "invalid-range",
                "Invalid pair refused before sampling either view");

            VerifySnapshotRejectsReadOnlyAlias(reservation + 4 * PageSize, aliasSlice);
            VerifyTransferDestinationBacking(address);

            var addresses = stackalloc nint[2] { reservation + PageSize, reservation + 3 * PageSize };
            var selectedPages = stackalloc nuint[2] { pages[1], pages[3] };

            Require(scatter(addresses, 2, selectedPages) != 0, "Scatter replacement splits tracked views");
            Require(free(count, pages) != 0, "Free page identifiers while views remain mapped");
            allocated = false;

            var splitBacking = PhysicalPageModule.CaptureMappedBacking(sourceSlice, BackingSnapshotLength);

            Require(sourceBacking.AsSpan().SequenceEqual(splitBacking.AsSpan()),
                "Adjacent physical runs retain their identity across view splits and page identifier release");

            Require(PhysicalPageModule.MapAlias(address + PageSize, address, 3 * PageSize),
                "Overlapping alias captures source before destination changes");
            Require(*(int*)reservation == 10 && *(int*)(reservation + PageSize) == 10
                                             && *(int*)(reservation + 2 * PageSize) == 21
                                             && *(int*)(reservation + 3 * PageSize) == 30,
                "Overlapping alias retains original source identities after physical IDs are freed");

            var replacementBacking = PhysicalPageModule.CaptureMappedBacking(sourceSlice, BackingSnapshotLength);
            var unchangedAliasBacking = PhysicalPageModule.CaptureMappedBacking(aliasSlice, BackingSnapshotLength);

            Require(!replacementBacking.IsDefault && replacementBacking.Length == 1 &&
                    replacementBacking[0].SectionId == sourceBacking[0].SectionId &&
                    replacementBacking[0].ByteOffset == BackingSnapshotOffset &&
                    sourceBacking.AsSpan().SequenceEqual(unchangedAliasBacking.AsSpan()),
                "Remapping changes the current slice and retains the historical snapshot");

            Require(map(reservation + 2 * PageSize, 1, null) == reservation + 2 * PageSize,
                "Unmap interior page");
            Require(*(int*)(reservation + PageSize) == 10 && *(int*)(reservation + 3 * PageSize) == 30,
                "Partial unmap preserves surviving views");
            Require(PhysicalPageModule.CaptureMappedBacking(sourceSlice, BackingSnapshotLength).IsDefault,
                "Mapped backing is unavailable when any queried bytes cross an unmapped page");

            Require(!PhysicalPageModule.MapAlias(address + 4 * PageSize, address + PageSize, 3 * PageSize),
                "Alias source containing an unmapped gap is rejected");
            Require(*(int*)(reservation + 4 * PageSize) == 21 && *(int*)(reservation + 5 * PageSize) == 30,
                "Invalid alias source leaves destination mappings unchanged");
            MappedGpuReservationContracts.VerifyLiveMapping(address);
            TextureGpuReservationContracts.VerifyLiveMapping(address);
            completed = true;
        }
        finally
        {
            var pagesFreed = !allocated || free(count, pages) != 0;
            var viewsUnmapped = map(reservation, ReservationPages, null) == reservation;
            var placeholdersCoalesced = VirtualFree(reservation, ReservationPages * PageSize, 0x8001) != 0;
            var reservationReleased = VirtualFree(reservation, 0, 0x8000) != 0;
            var cleanedUp = pagesFreed && viewsUnmapped && placeholdersCoalesced && reservationReleased;

            if (completed)
            {
                Require(cleanedUp, "Release physical mapping test resources");
            }
            else if (!cleanedUp)
            {
                Console.Error.WriteLine("[physical-page-tests] Cleanup incomplete after the original failure.");
            }
        }
    }

    private static void VerifyTransferDestinationBacking(ulong mappedSource)
    {
        const uint reserve = 0x2000;
        const uint commit = 0x1000;
        const uint readWrite = 4;
        const uint release = 0x8000;
        var privateMemory = VirtualAlloc2(-1, 0, 2 * PageSize, reserve | commit, readWrite, 0, 0);
        var reservedMemory = VirtualAlloc2(-1, 0, 2 * PageSize, reserve, readWrite, 0, 0);

        try
        {
            Require(privateMemory != 0 && reservedMemory != 0, "Allocate mixed backing fixtures");
            var privateAddress = (ulong)(nuint)privateMemory;
            var reservedAddress = (ulong)(nuint)reservedMemory;
            var (from, to) = PhysicalPageModule.DescribeTransferBackingPair(mappedSource, PageSize,
                privateAddress + 19, PageSize + 37);
            Require(from.Status == "complete" && to.Status == "private-committed" && to.Runs.Length == 1 &&
                    to.Runs[0] == (privateAddress, 19UL, (ulong)PageSize + 37),
                "Mapped source and byte-exact private destination classified separately");
            var (_, mappedOnly) = PhysicalPageModule.DescribeMappedBackingPair(mappedSource, PageSize,
                privateAddress, PageSize);
            Require(mappedOnly.Status == "missing-tracked-view", "Mapped-only contract remains unchanged");
            var (privateSource, mappedDestination) = PhysicalPageModule.DescribeTransferBackingPair(
                privateAddress + 19, PageSize + 37, mappedSource, PageSize);
            Require(privateSource.Status == "private-committed" &&
                    privateSource.Runs.AsSpan().SequenceEqual(to.Runs.AsSpan()) &&
                    mappedDestination.Status == "complete"
                    && mappedDestination.Runs.AsSpan().SequenceEqual(from.Runs.AsSpan()),
                "Private source and mapped destination are classified in the same transaction");
            var (privatePairSource, privatePairDestination) = PhysicalPageModule.DescribeTransferBackingPair(
                privateAddress, PageSize, privateAddress + PageSize, PageSize);
            Require(privatePairSource.Status == "private-committed"
                    && privatePairDestination.Status == "private-committed" &&
                    privatePairSource.Runs[0] == (privateAddress, 0UL, PageSize) &&
                    privatePairDestination.Runs[0] == (privateAddress, PageSize, PageSize),
                "Disjoint private ranges retain allocation-relative identities");

            var (_, pending) = PhysicalPageModule.DescribeTransferBackingPair(mappedSource, PageSize,
                reservedAddress, PageSize);
            Require(pending.Status == "reserved-destination", "Reservation is not reported as committed");
            Require(VirtualAlloc2(-1, reservedMemory, PageSize, commit, readWrite, 0, 0) == reservedMemory,
                "Commit deferred destination");
            var (_, ready) = PhysicalPageModule.DescribeTransferBackingPair(mappedSource, PageSize,
                reservedAddress, PageSize);
            Require(ready.Status == "private-committed" && ready.Runs.AsSpan().SequenceEqual(pending.Runs.AsSpan()),
                "Deferred private destination is classified after actual commitment");
            var (_, mixed) = PhysicalPageModule.DescribeTransferBackingPair(mappedSource, PageSize,
                reservedAddress, 2 * PageSize);
            Require(mixed.Status != "complete" && mixed.Status != "private-committed" &&
                    mixed.Status != "reserved-destination", "Partially committed destination rejected");

            Require(VirtualProtect(privateMemory + PageSize, PageSize, ReadOnlyPageProtection, out _) != 0,
                "Protect part of private destination");
            var (_, inaccessible) = PhysicalPageModule.DescribeTransferBackingPair(mappedSource, PageSize,
                privateAddress, 2 * PageSize);
            Require(inaccessible.Status != "private-committed", "Read-only private destination rejected");
            var (_, aliased) = PhysicalPageModule.DescribeTransferBackingPair(mappedSource, PageSize,
                mappedSource, PageSize);
            Require(aliased.Status == "complete" && aliased.Runs.AsSpan().SequenceEqual(from.Runs.AsSpan()),
                "Mapped aliases retain original section identities");
        }
        finally
        {
            if (privateMemory != 0)
            {
                _ = VirtualFree(privateMemory, 0, release);
            }

            if (reservedMemory != 0)
            {
                _ = VirtualFree(reservedMemory, 0, release);
            }
        }
    }

    private static void VerifySnapshotRejectsReadOnlyAlias(nint alias, ulong slice)
    {
        var expected = PhysicalPageModule.CaptureMappedBacking(slice, BackingSnapshotLength);
        var expectedFirstByte = *(byte*)(nuint)slice;
        var expectedSecondWord = *(int*)(alias + PageSize);

        Require(VirtualProtect(alias, PageSize, ReadOnlyPageProtection, out var previous) != 0,
            "Protect the first page of a physical alias as read-only");

        try
        {
            Require(PhysicalPageModule.CaptureMappedBacking(slice, BackingSnapshotLength).IsDefault,
                "Mapped backing is unavailable when a view loses its writable protection");
            Require(!expected.IsDefaultOrEmpty &&
                    PhysicalPageModule.CaptureSampledTextureBacking(slice, BackingSnapshotLength, expected, false, () =>
                    {
                        return *(byte*)(nuint)slice == expectedFirstByte && *(int*)(alias + PageSize) == expectedSecondWord;
                    }) == MappedTextureSnapshotStatus.Captured,
                "Sampled texture bytes remain readable across the read-only protection split");
        }
        finally
        {
            Require(VirtualProtect(alias, PageSize, previous, out _) != 0,
                "Restore the writable protection of the physical alias");
        }
    }

    private static void VerifyLatePagePublication(nint address, nuint* pages)
    {
        const int boundaryOffset = PageSize - 1;
        var boundary = new Span<byte>((void*)(address + boundaryOffset), 3);
        Span<byte> original = stackalloc byte[boundary.Length];
        boundary.CopyTo(original);

        var destination = stackalloc nuint[2] { pages[0], 0 };
        ReadOnlySpan<byte> payload = [0x4D, 0xA1, 0xB2];

        try
        {
            Require(!PhysicalPageModule.WritePhysical(destination, boundaryOffset, payload, out var failure) &&
                    failure == PhysicalPageWriteFailure.UnpublishedPage && boundary.SequenceEqual(original),
                "An unpublished destination page leaves preceding pages untouched");

            destination[1] = nuint.MaxValue;
            Require(!PhysicalPageModule.WritePhysical(destination, boundaryOffset, payload, out failure) &&
                    failure == PhysicalPageWriteFailure.UnknownPage && boundary.SequenceEqual(original),
                "An unknown destination page leaves preceding pages untouched");

            destination[1] = pages[1];
            Require(PhysicalPageModule.WritePhysical(destination, boundaryOffset, payload, out failure) &&
                    failure == PhysicalPageWriteFailure.None && boundary.SequenceEqual(payload),
                "A published destination accepts a write across a page boundary");
        }
        finally
        {
            original.CopyTo(boundary);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"{message}; last error={Marshal.GetLastPInvokeError()}.");
        }
    }

    [LibraryImport("kernelbase.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint VirtualAlloc2(nint process, nint address, nuint size, uint allocationType,
        uint protection, nint parameters, uint parameterCount);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int VirtualFree(nint address, nuint size, uint freeType);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int VirtualProtect(nint address, nuint size, uint protection, out uint previous);
}
