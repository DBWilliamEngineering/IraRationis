// /*
//  * @file TextureGpuReservationContracts.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Memory\TextureGpuReservationContracts.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file TextureGpuReservationContracts.cs
 * @description Verifies sampled texture authority across resource release and remapping.
 * @author Damon William
 * @date 2026-12-04
 */

using System.Collections.Immutable;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.HLE.Memory;

namespace IraRationis.Runtime.Tests.Memory;

internal static unsafe class TextureGpuReservationContracts
{
    private const ulong PageSize = 64UL << 10;

    private const ulong TextureBytes = 16UL << 10;

    private const ulong VirtualAddress = 0xB58029000;

    private const ulong PreviousAddress = 0xB58000000;

    private const ulong PreviousBytes = 0x1FE0000;

    private const uint SourceValue = 0x76543210;

    internal static void Run()
    {
        var index = new TextureGpuReservationIndex(
            capacity: 8,
            maximumReservationBytes: PreviousBytes);

        Require(
            condition: index.TryReserve(
                generation: 1,
                address: PreviousAddress,
                bytes: PreviousBytes),
            contract: "reserve the previous target");

        Require(
            condition: index.TryReserve(
                generation: 2,
                address: VirtualAddress,
                bytes: TextureBytes),
            contract: "reserve an overlapping live target");

        index.ObserveMapping(
            address: PreviousAddress,
            bytes: PageSize,
            section: 1,
            offset: 0);

        index.Retire(generation: 1);

        Require(
            condition: index.AssessRead(
                address: VirtualAddress,
                bytes: TextureBytes,
                runs: [(2, 0, TextureBytes)])
            == MappedTextureSnapshotStatus.LiveGpuReservation,
            contract: "preserve the second live reservation");

        index.Retire(generation: 2);

        index.ObserveMapping(
            address: PreviousAddress,
            bytes: PageSize,
            section: 2,
            offset: 0);

        Require(
            condition: index.AssessRead(
                address: PreviousAddress,
                bytes: TextureBytes,
                runs: [(2, 0, TextureBytes)])
            == MappedTextureSnapshotStatus.Available,
            contract: "admit new physical bytes after virtual reuse");

        Require(
            condition: index.AssessRead(
                address: VirtualAddress,
                bytes: TextureBytes,
                runs: [(1, 0, TextureBytes)])
            == MappedTextureSnapshotStatus.HistoricalPhysicalOverlap,
            contract: "retain history at every alias");

        Require(
            condition: index.AssessRead(
                address: VirtualAddress,
                bytes: TextureBytes,
                runs: [(1, PageSize, TextureBytes)])
            == MappedTextureSnapshotStatus.Available,
            contract: "preserve disjoint bytes of the same section");

        Require(
            condition: index.AssessRead(
                address: VirtualAddress,
                bytes: TextureBytes,
                runs: [(2, 0, TextureBytes - 1)])
            == MappedTextureSnapshotStatus.MappingUnavailable,
            contract: "reject incomplete physical coverage");

        var bounded = new TextureGpuReservationIndex(
            capacity: 1,
            maximumReservationBytes: PageSize);

        Require(
            condition: bounded.TryReserve(
                generation: 1,
                address: PreviousAddress,
                bytes: PageSize)
            && bounded.TryReserve(
                generation: 1,
                address: PreviousAddress,
                bytes: PageSize)
            && !bounded.TryReserve(
                generation: 2,
                address: VirtualAddress,
                bytes: PageSize),
            contract: "bound distinct reservations");

        bounded.Retire(generation: 1);

        Require(
            condition: bounded.AssessRead(
                address: VirtualAddress,
                bytes: TextureBytes,
                runs: [(2, 0, TextureBytes)])
            == MappedTextureSnapshotStatus.HistoryIncomplete,
            contract: "retain failure after capacity exhaustion");

        Console.WriteLine(value: "Texture GPU reservation lifetime, alias and capacity contracts passed.");
    }

    internal static void VerifyLiveMapping(
        ulong reservation)
    {
        const long generation = 1;
        const ulong wordOffset = 32;
        var recycledPage = reservation + 6 * PageSize;
        var recycledWord = recycledPage + wordOffset;
        var otherBacking = reservation + 4 * PageSize;
        var oldAlias = reservation + wordOffset;
        var readCount = 0;

        bool ReadWord()
        {
            readCount++;

            return *(uint*)(nuint)recycledWord == SourceValue;
        }

        Require(
            condition: PhysicalPageModule.CaptureSampledTextureBacking(
                address: recycledWord,
                bytes: sizeof(uint),
                expected: default(ImmutableArray<(ulong SectionId, ulong ByteOffset, ulong ByteLength)>),
                allowUntracked: false,
                read: ReadWord)
            == MappedTextureSnapshotStatus.Untracked
            && readCount == 0,
            contract: "reject an untracked address with a historical overlap");

        Require(
            condition: PhysicalPageModule.CaptureSampledTextureBacking(
                address: recycledWord,
                bytes: sizeof(uint),
                expected: default(ImmutableArray<(ulong SectionId, ulong ByteOffset, ulong ByteLength)>),
                allowUntracked: false,
                read: ReadWord,
                allowRetiredPrivate: true)
            == MappedTextureSnapshotStatus.PrivateBackingUnavailable
            && readCount == 0,
            contract: "refuse uncommitted backing for a whole texture read");

        Require(
            condition: PhysicalPageModule.ReserveTextureGpuBacking(
                generation: generation,
                address: recycledPage,
                bytes: PageSize)
            && PhysicalPageModule.MapAlias(
                destination: recycledPage,
                source: reservation,
                size: PageSize),
            contract: "map a page into a live target");

        var prior = PhysicalPageModule.CaptureMappedBacking(
            address: recycledWord,
            size: sizeof(uint));

        Require(
            condition: PhysicalPageModule.CaptureSampledTextureBacking(
                address: recycledWord,
                bytes: sizeof(uint),
                expected: prior,
                allowUntracked: false,
                read: ReadWord)
            == MappedTextureSnapshotStatus.LiveGpuReservation
            && readCount == 0,
            contract: "refuse live virtual overlap");

        PhysicalPageModule.RetireTextureGpuBacking(generation: generation);

        Require(
            condition: PhysicalPageModule.CaptureSampledTextureBacking(
                address: oldAlias,
                bytes: sizeof(uint),
                expected: default(ImmutableArray<(ulong SectionId, ulong ByteOffset, ulong ByteLength)>),
                allowUntracked: false,
                read: ReadWord,
                allowRetiredPrivate: true)
            == MappedTextureSnapshotStatus.HistoricalPhysicalOverlap
            && readCount == 0,
            contract: "refuse historical physical overlap at another address");

        Require(
            condition: PhysicalPageModule.MapAlias(
                destination: recycledPage,
                source: otherBacking,
                size: PageSize),
            contract: "remap to a fresh physical offset");

        var current = PhysicalPageModule.CaptureMappedBacking(
            address: recycledWord,
            size: sizeof(uint));

        *(uint*)(nuint)(otherBacking + wordOffset) = SourceValue;

        Require(
            condition: PhysicalPageModule.CaptureSampledTextureBacking(
                address: recycledWord,
                bytes: sizeof(uint),
                expected: prior,
                allowUntracked: false,
                read: ReadWord)
            == MappedTextureSnapshotStatus.MappingChanged
            && readCount == 0,
            contract: "refuse a stale recorded mapping");

        Require(
            condition: PhysicalPageModule.CaptureSampledTextureBacking(
                address: recycledWord,
                bytes: sizeof(uint),
                expected: current,
                allowUntracked: false,
                read: ReadWord)
            == MappedTextureSnapshotStatus.Captured
            && readCount == 1,
            contract: "read the exact replacement bytes");

        Require(
            condition: PhysicalPageModule.CaptureSampledTextureBacking(
                address: recycledPage + PageSize - 2,
                bytes: sizeof(uint),
                expected: default(ImmutableArray<(ulong SectionId, ulong ByteOffset, ulong ByteLength)>),
                allowUntracked: true,
                read: ReadWord)
            == MappedTextureSnapshotStatus.MappingUnavailable
            && readCount == 1,
            contract: "refuse a view with only partial tracked coverage");

        Require(
            condition: PhysicalPageModule.CaptureSampledTextureBacking(
                address: recycledPage,
                bytes: 2 * PageSize,
                expected: default(ImmutableArray<(ulong SectionId, ulong ByteOffset, ulong ByteLength)>),
                allowUntracked: false,
                read: ReadWord,
                activeRanges: [(recycledWord, sizeof(uint))])
            == MappedTextureSnapshotStatus.Captured
            && readCount == 2,
            contract: "read a resident selection beside an unmapped mip");

        Require(
            condition: PhysicalPageModule.CaptureSampledTextureBacking(
                address: recycledPage,
                bytes: 2 * PageSize,
                expected: default(ImmutableArray<(ulong SectionId, ulong ByteOffset, ulong ByteLength)>),
                allowUntracked: false,
                read: ReadWord,
                activeRanges: [(recycledWord, sizeof(uint)), (recycledWord + 1, sizeof(uint))])
            == MappedTextureSnapshotStatus.MappingUnavailable
            && readCount == 2,
            contract: "reject overlapping read ranges");

        Console.WriteLine(value: "Texture CPU snapshot contracts passed with Windows physical remaps and exact bytes.");
    }

    private static void Require(
        bool condition,
        string contract)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: $"Texture GPU reservation contract failed to {contract}.");
        }
    }
}
