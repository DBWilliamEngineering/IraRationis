// /*
//  * @file PhysicalPageTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Memory\PhysicalPageTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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

        var registry = new HleRegistry(modules: [PhysicalPageModule.Create()]);

        nuint Export(
            string name)
        {
            return registry.Lookup(
                    dll: "xmem.dll",
                    symbol: name)
                ?? throw new InvalidOperationException(message: $"Missing physical page export {name}.");
        }

        var allocate
            = (delegate* unmanaged[Stdcall]<ulong, nuint*, nuint*, int>)Export(name: "XMemAllocatePhysicalPages");

        var free = (delegate* unmanaged[Stdcall]<nuint, nuint*, int>)Export(name: "XMemFreePhysicalPages");
        var map = (delegate* unmanaged[Stdcall]<nint, nuint, nuint*, nint>)Export(name: "XMemMapPhysicalPages");

        var scatter = (delegate* unmanaged[Stdcall]<nint*, nuint, nuint*, int>)Export(
            name: "XMemMapPhysicalPagesScatter");

        var reservation = VirtualAlloc2(
            process: -1,
            address: 0,
            size: ReservationPages * PageSize,
            allocationType: 0x42000,
            protection: 1,
            parameters: 0,
            parameterCount: 0);

        Require(
            condition: reservation != 0,
            message: "Reserve physical mapping placeholders");

        var pages = stackalloc nuint[4];
        var allocated = false;
        var completed = false;
        nuint count = 4;

        try
        {
            Require(
                condition: allocate(
                    0,
                    &count,
                    pages)
                != 0
                && count == 4,
                message: "Allocate physical pages");

            allocated = true;

            Require(
                condition: map(
                    reservation,
                    count,
                    pages)
                == reservation,
                message: "Map contiguous physical pages");

            for (var page = 0; page < 4; page++)
            {
                *(int*)(reservation + page * PageSize) = (page + 1) * 10;
            }

            VerifyLatePagePublication(
                address: reservation,
                pages: pages);

            var address = (ulong)(nuint)reservation;

            Require(
                condition: PhysicalPageModule.MapAlias(
                    destination: address + 4 * PageSize,
                    source: address + PageSize,
                    size: 2 * PageSize),
                message: "Alias interior portion of contiguous view");

            Require(
                condition: *(int*)(reservation + 4 * PageSize) == 20 && *(int*)(reservation + 5 * PageSize) == 30,
                message: "Alias preserves physical offsets");

            *(int*)(reservation + 4 * PageSize) = 21;

            Require(
                condition: *(int*)(reservation + PageSize) == 21,
                message: "Alias shares backing storage");

            var sourceSlice = address + PageSize + BackingSnapshotOffset;
            var aliasSlice = address + 4 * PageSize + BackingSnapshotOffset;

            var sourceBacking = PhysicalPageModule.CaptureMappedBacking(
                address: sourceSlice,
                size: BackingSnapshotLength);

            var aliasBacking = PhysicalPageModule.CaptureMappedBacking(
                address: aliasSlice,
                size: BackingSnapshotLength);

            Require(
                condition: !sourceBacking.IsDefault
                && sourceBacking.Length == 1
                && sourceBacking[index: 0].ByteOffset == PageSize + BackingSnapshotOffset
                && sourceBacking[index: 0].ByteLength == BackingSnapshotLength
                && sourceBacking
                    .AsSpan()
                    .SequenceEqual(other: aliasBacking.AsSpan()),
                message: "Byte-exact mapped backing matches across virtual aliases");

            (var pairedSource, var pairedAlias) = PhysicalPageModule.DescribeMappedBackingPair(
                source: sourceSlice,
                sourceBytes: BackingSnapshotLength,
                destination: aliasSlice,
                destinationBytes: BackingSnapshotLength);

            Require(
                condition: pairedSource.Status == "complete"
                && pairedAlias.Status == "complete"
                && pairedSource
                    .Runs.AsSpan()
                    .SequenceEqual(other: pairedAlias.Runs.AsSpan()),
                message: "Paired snapshot captures exact alias identities in one transaction");

            (var firstPage, var lastPage) = PhysicalPageModule.DescribeMappedBackingPair(
                source: address,
                sourceBytes: PageSize,
                destination: address + 3 * PageSize,
                destinationBytes: PageSize);

            Require(
                condition: firstPage.Status == "complete"
                && lastPage.Status == "complete"
                && firstPage.Runs[index: 0].SectionId == lastPage.Runs[index: 0].SectionId
                && firstPage.Runs[index: 0].ByteOffset + firstPage.Runs[index: 0].ByteLength
                <= lastPage.Runs[index: 0].ByteOffset,
                message: "Paired snapshot identifies disjoint byte ranges in one physical section");

            (var invalidSource, var invalidDestination) = PhysicalPageModule.DescribeMappedBackingPair(
                source: 0,
                sourceBytes: PageSize,
                destination: address,
                destinationBytes: PageSize);

            Require(
                condition: invalidSource.Status == "invalid-range" && invalidDestination.Status == "invalid-range",
                message: "Invalid pair refused before sampling either view");

            VerifySnapshotRejectsReadOnlyAlias(
                alias: reservation + 4 * PageSize,
                slice: aliasSlice);

            VerifyTransferDestinationBacking(mappedSource: address);

            var addresses = stackalloc nint[2] { reservation + PageSize, reservation + 3 * PageSize };
            var selectedPages = stackalloc nuint[2] { pages[1], pages[3] };

            Require(
                condition: scatter(
                    addresses,
                    2,
                    selectedPages)
                != 0,
                message: "Scatter replacement splits tracked views");

            Require(
                condition: free(
                    count,
                    pages)
                != 0,
                message: "Free page identifiers while views remain mapped");

            allocated = false;

            var splitBacking = PhysicalPageModule.CaptureMappedBacking(
                address: sourceSlice,
                size: BackingSnapshotLength);

            Require(
                condition: sourceBacking
                    .AsSpan()
                    .SequenceEqual(other: splitBacking.AsSpan()),
                message: "Adjacent physical runs retain their identity across view splits and page identifier release");

            Require(
                condition: PhysicalPageModule.MapAlias(
                    destination: address + PageSize,
                    source: address,
                    size: 3 * PageSize),
                message: "Overlapping alias captures source before destination changes");

            Require(
                condition: *(int*)reservation == 10
                && *(int*)(reservation + PageSize) == 10
                && *(int*)(reservation + 2 * PageSize) == 21
                && *(int*)(reservation + 3 * PageSize) == 30,
                message: "Overlapping alias retains original source identities after physical IDs are freed");

            var replacementBacking = PhysicalPageModule.CaptureMappedBacking(
                address: sourceSlice,
                size: BackingSnapshotLength);

            var unchangedAliasBacking = PhysicalPageModule.CaptureMappedBacking(
                address: aliasSlice,
                size: BackingSnapshotLength);

            Require(
                condition: !replacementBacking.IsDefault
                && replacementBacking.Length == 1
                && replacementBacking[index: 0].SectionId == sourceBacking[index: 0].SectionId
                && replacementBacking[index: 0].ByteOffset == BackingSnapshotOffset
                && sourceBacking
                    .AsSpan()
                    .SequenceEqual(other: unchangedAliasBacking.AsSpan()),
                message: "Remapping changes the current slice and retains the historical snapshot");

            Require(
                condition: map(
                    reservation + 2 * PageSize,
                    1,
                    null)
                == reservation + 2 * PageSize,
                message: "Unmap interior page");

            Require(
                condition: *(int*)(reservation + PageSize) == 10 && *(int*)(reservation + 3 * PageSize) == 30,
                message: "Partial unmap preserves surviving views");

            Require(
                condition: PhysicalPageModule.CaptureMappedBacking(
                        address: sourceSlice,
                        size: BackingSnapshotLength)
                    .IsDefault,
                message: "Mapped backing is unavailable when any queried bytes cross an unmapped page");

            Require(
                condition: !PhysicalPageModule.MapAlias(
                    destination: address + 4 * PageSize,
                    source: address + PageSize,
                    size: 3 * PageSize),
                message: "Alias source containing an unmapped gap is rejected");

            Require(
                condition: *(int*)(reservation + 4 * PageSize) == 21 && *(int*)(reservation + 5 * PageSize) == 30,
                message: "Invalid alias source leaves destination mappings unchanged");

            MappedGpuReservationContracts.VerifyLiveMapping(address: address);
            TextureGpuReservationContracts.VerifyLiveMapping(reservation: address);
            completed = true;
        }
        finally
        {
            var pagesFreed = !allocated
                || free(
                    count,
                    pages)
                != 0;

            var viewsUnmapped = map(
                    reservation,
                    ReservationPages,
                    null)
                == reservation;

            var placeholdersCoalesced = VirtualFree(
                    address: reservation,
                    size: ReservationPages * PageSize,
                    freeType: 0x8001)
                != 0;

            var reservationReleased = VirtualFree(
                    address: reservation,
                    size: 0,
                    freeType: 0x8000)
                != 0;

            var cleanedUp = pagesFreed && viewsUnmapped && placeholdersCoalesced && reservationReleased;

            if (completed)
            {
                Require(
                    condition: cleanedUp,
                    message: "Release physical mapping test resources");
            }
            else if (!cleanedUp)
            {
                Console.Error.WriteLine(value: "[physical-page-tests] Cleanup incomplete after the original failure.");
            }
        }
    }

    private static void VerifyTransferDestinationBacking(
        ulong mappedSource)
    {
        const uint reserve = 0x2000;
        const uint commit = 0x1000;
        const uint readWrite = 4;
        const uint release = 0x8000;

        var privateMemory = VirtualAlloc2(
            process: -1,
            address: 0,
            size: 2 * PageSize,
            allocationType: reserve | commit,
            protection: readWrite,
            parameters: 0,
            parameterCount: 0);

        var reservedMemory = VirtualAlloc2(
            process: -1,
            address: 0,
            size: 2 * PageSize,
            allocationType: reserve,
            protection: readWrite,
            parameters: 0,
            parameterCount: 0);

        try
        {
            Require(
                condition: privateMemory != 0 && reservedMemory != 0,
                message: "Allocate mixed backing fixtures");

            var privateAddress = (ulong)(nuint)privateMemory;
            var reservedAddress = (ulong)(nuint)reservedMemory;

            (var from, var to) = PhysicalPageModule.DescribeTransferBackingPair(
                source: mappedSource,
                sourceBytes: PageSize,
                destination: privateAddress + 19,
                destinationBytes: PageSize + 37);

            Require(
                condition: from.Status == "complete"
                && to.Status == "private-committed"
                && to.Runs.Length == 1
                && to.Runs[index: 0] == (privateAddress, 19UL, (ulong)PageSize + 37),
                message: "Mapped source and byte-exact private destination classified separately");

            (var _, var mappedOnly) = PhysicalPageModule.DescribeMappedBackingPair(
                source: mappedSource,
                sourceBytes: PageSize,
                destination: privateAddress,
                destinationBytes: PageSize);

            Require(
                condition: mappedOnly.Status == "missing-tracked-view",
                message: "Mapped-only contract remains unchanged");

            (var privateSource, var mappedDestination) = PhysicalPageModule.DescribeTransferBackingPair(
                source: privateAddress + 19,
                sourceBytes: PageSize + 37,
                destination: mappedSource,
                destinationBytes: PageSize);

            Require(
                condition: privateSource.Status == "private-committed"
                && privateSource
                    .Runs.AsSpan()
                    .SequenceEqual(other: to.Runs.AsSpan())
                && mappedDestination.Status == "complete"
                && mappedDestination
                    .Runs.AsSpan()
                    .SequenceEqual(other: from.Runs.AsSpan()),
                message: "Private source and mapped destination are classified in the same transaction");

            (var privatePairSource, var privatePairDestination) = PhysicalPageModule.DescribeTransferBackingPair(
                source: privateAddress,
                sourceBytes: PageSize,
                destination: privateAddress + PageSize,
                destinationBytes: PageSize);

            Require(
                condition: privatePairSource.Status == "private-committed"
                && privatePairDestination.Status == "private-committed"
                && privatePairSource.Runs[index: 0] == (privateAddress, 0UL, PageSize)
                && privatePairDestination.Runs[index: 0] == (privateAddress, PageSize, PageSize),
                message: "Disjoint private ranges retain allocation-relative identities");

            (var _, var pending) = PhysicalPageModule.DescribeTransferBackingPair(
                source: mappedSource,
                sourceBytes: PageSize,
                destination: reservedAddress,
                destinationBytes: PageSize);

            Require(
                condition: pending.Status == "reserved-destination",
                message: "Reservation is not reported as committed");

            Require(
                condition: VirtualAlloc2(
                    process: -1,
                    address: reservedMemory,
                    size: PageSize,
                    allocationType: commit,
                    protection: readWrite,
                    parameters: 0,
                    parameterCount: 0)
                == reservedMemory,
                message: "Commit deferred destination");

            (var _, var ready) = PhysicalPageModule.DescribeTransferBackingPair(
                source: mappedSource,
                sourceBytes: PageSize,
                destination: reservedAddress,
                destinationBytes: PageSize);

            Require(
                condition: ready.Status == "private-committed"
                && ready
                    .Runs.AsSpan()
                    .SequenceEqual(other: pending.Runs.AsSpan()),
                message: "Deferred private destination is classified after actual commitment");

            (var _, var mixed) = PhysicalPageModule.DescribeTransferBackingPair(
                source: mappedSource,
                sourceBytes: PageSize,
                destination: reservedAddress,
                destinationBytes: 2 * PageSize);

            Require(
                condition: mixed.Status != "complete"
                && mixed.Status != "private-committed"
                && mixed.Status != "reserved-destination",
                message: "Partially committed destination rejected");

            Require(
                condition: VirtualProtect(
                    address: privateMemory + PageSize,
                    size: PageSize,
                    protection: ReadOnlyPageProtection,
                    previous: out var _)
                != 0,
                message: "Protect part of private destination");

            (var _, var inaccessible) = PhysicalPageModule.DescribeTransferBackingPair(
                source: mappedSource,
                sourceBytes: PageSize,
                destination: privateAddress,
                destinationBytes: 2 * PageSize);

            Require(
                condition: inaccessible.Status != "private-committed",
                message: "Read-only private destination rejected");

            (var _, var aliased) = PhysicalPageModule.DescribeTransferBackingPair(
                source: mappedSource,
                sourceBytes: PageSize,
                destination: mappedSource,
                destinationBytes: PageSize);

            Require(
                condition: aliased.Status == "complete"
                && aliased
                    .Runs.AsSpan()
                    .SequenceEqual(other: from.Runs.AsSpan()),
                message: "Mapped aliases retain original section identities");
        }
        finally
        {
            if (privateMemory != 0)
            {
                _ = VirtualFree(
                    address: privateMemory,
                    size: 0,
                    freeType: release);
            }

            if (reservedMemory != 0)
            {
                _ = VirtualFree(
                    address: reservedMemory,
                    size: 0,
                    freeType: release);
            }
        }
    }

    private static void VerifySnapshotRejectsReadOnlyAlias(
        nint alias,
        ulong slice)
    {
        var expected = PhysicalPageModule.CaptureMappedBacking(
            address: slice,
            size: BackingSnapshotLength);

        var expectedFirstByte = *(byte*)(nuint)slice;
        var expectedSecondWord = *(int*)(alias + PageSize);

        Require(
            condition: VirtualProtect(
                address: alias,
                size: PageSize,
                protection: ReadOnlyPageProtection,
                previous: out var previous)
            != 0,
            message: "Protect the first page of a physical alias as read-only");

        try
        {
            Require(
                condition: PhysicalPageModule.CaptureMappedBacking(
                        address: slice,
                        size: BackingSnapshotLength)
                    .IsDefault,
                message: "Mapped backing is unavailable when a view loses its writable protection");

            Require(
                condition: !expected.IsDefaultOrEmpty
                && PhysicalPageModule.CaptureSampledTextureBacking(
                    address: slice,
                    bytes: BackingSnapshotLength,
                    expected: expected,
                    allowUntracked: false,
                    read: () =>
                    {
                        return *(byte*)(nuint)slice == expectedFirstByte
                            && *(int*)(alias + PageSize) == expectedSecondWord;
                    })
                == MappedTextureSnapshotStatus.Captured,
                message: "Sampled texture bytes remain readable across the read-only protection split");
        }
        finally
        {
            Require(
                condition: VirtualProtect(
                    address: alias,
                    size: PageSize,
                    protection: previous,
                    previous: out var _)
                != 0,
                message: "Restore the writable protection of the physical alias");
        }
    }

    private static void VerifyLatePagePublication(
        nint address,
        nuint* pages)
    {
        const int boundaryOffset = PageSize - 1;

        var boundary = new Span<byte>(
            pointer: (void*)(address + boundaryOffset),
            length: 3);

        Span<byte> original = stackalloc byte[boundary.Length];
        boundary.CopyTo(destination: original);

        var destination = stackalloc nuint[2] { pages[0], 0 };
        ReadOnlySpan<byte> payload = [0x4D, 0xA1, 0xB2];

        try
        {
            Require(
                condition: !PhysicalPageModule.WritePhysical(
                    pages: destination,
                    offset: boundaryOffset,
                    data: payload,
                    failure: out var failure)
                && failure == PhysicalPageWriteFailure.UnpublishedPage
                && boundary.SequenceEqual(other: original),
                message: "An unpublished destination page leaves preceding pages untouched");

            destination[1] = nuint.MaxValue;

            Require(
                condition: !PhysicalPageModule.WritePhysical(
                    pages: destination,
                    offset: boundaryOffset,
                    data: payload,
                    failure: out failure)
                && failure == PhysicalPageWriteFailure.UnknownPage
                && boundary.SequenceEqual(other: original),
                message: "An unknown destination page leaves preceding pages untouched");

            destination[1] = pages[1];

            Require(
                condition: PhysicalPageModule.WritePhysical(
                    pages: destination,
                    offset: boundaryOffset,
                    data: payload,
                    failure: out failure)
                && failure == PhysicalPageWriteFailure.None
                && boundary.SequenceEqual(other: payload),
                message: "A published destination accepts a write across a page boundary");
        }
        finally
        {
            original.CopyTo(destination: boundary);
        }
    }

    private static void Require(
        bool condition,
        string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: $"{message}; last error={Marshal.GetLastPInvokeError()}.");
        }
    }

    [LibraryImport(
         libraryName: "kernelbase.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint VirtualAlloc2(
        nint process,
        nint address,
        nuint size,
        uint allocationType,
        uint protection,
        nint parameters,
        uint parameterCount);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int VirtualFree(
        nint address,
        nuint size,
        uint freeType);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int VirtualProtect(
        nint address,
        nuint size,
        uint protection,
        out uint previous);
}
