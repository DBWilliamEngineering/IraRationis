/*
 * @file TextureGpuReservationContracts.cs
 * @description Verifies sampled texture authority across resource release and remapping.
 * @author Damon William
 * @date 2026-12-04
 */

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
        var index = new TextureGpuReservationIndex(8, PreviousBytes);

        Require(index.TryReserve(1, PreviousAddress, PreviousBytes), "reserve the previous target");
        Require(index.TryReserve(2, VirtualAddress, TextureBytes), "reserve an overlapping live target");
        index.ObserveMapping(PreviousAddress, PageSize, 1, 0);
        index.Retire(1);

        Require(index.AssessRead(VirtualAddress, TextureBytes, [(2, 0, TextureBytes)]) ==
                MappedTextureSnapshotStatus.LiveGpuReservation, "preserve the second live reservation");

        index.Retire(2);
        index.ObserveMapping(PreviousAddress, PageSize, 2, 0);

        Require(index.AssessRead(PreviousAddress, TextureBytes, [(2, 0, TextureBytes)]) ==
                MappedTextureSnapshotStatus.Available, "admit new physical bytes after virtual reuse");
        Require(index.AssessRead(VirtualAddress, TextureBytes, [(1, 0, TextureBytes)]) ==
                MappedTextureSnapshotStatus.HistoricalPhysicalOverlap, "retain history at every alias");
        Require(index.AssessRead(VirtualAddress, TextureBytes, [(1, PageSize, TextureBytes)]) ==
                MappedTextureSnapshotStatus.Available, "preserve disjoint bytes of the same section");
        Require(index.AssessRead(VirtualAddress, TextureBytes, [(2, 0, TextureBytes - 1)]) ==
                MappedTextureSnapshotStatus.MappingUnavailable, "reject incomplete physical coverage");

        var bounded = new TextureGpuReservationIndex(1, PageSize);

        Require(bounded.TryReserve(1, PreviousAddress, PageSize) &&
                bounded.TryReserve(1, PreviousAddress, PageSize) &&
                !bounded.TryReserve(2, VirtualAddress, PageSize), "bound distinct reservations");
        bounded.Retire(1);
        Require(bounded.AssessRead(VirtualAddress, TextureBytes, [(2, 0, TextureBytes)]) ==
                MappedTextureSnapshotStatus.HistoryIncomplete, "retain failure after capacity exhaustion");

        Console.WriteLine("Texture GPU reservation lifetime, alias and capacity contracts passed.");
    }

    internal static void VerifyLiveMapping(ulong reservation)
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

        Require(PhysicalPageModule.CaptureSampledTextureBacking(recycledWord, sizeof(uint), default, false,
                    ReadWord) == MappedTextureSnapshotStatus.Untracked && readCount == 0,
            "reject an untracked address with a historical overlap");
        Require(PhysicalPageModule.CaptureSampledTextureBacking(recycledWord, sizeof(uint), default, false,
                    ReadWord, allowRetiredPrivate: true) == MappedTextureSnapshotStatus.PrivateBackingUnavailable &&
                readCount == 0, "refuse uncommitted backing for a whole texture read");
        Require(PhysicalPageModule.ReserveTextureGpuBacking(generation, recycledPage, PageSize) &&
                PhysicalPageModule.MapAlias(recycledPage, reservation, PageSize), "map a page into a live target");

        var prior = PhysicalPageModule.CaptureMappedBacking(recycledWord, sizeof(uint));

        Require(PhysicalPageModule.CaptureSampledTextureBacking(recycledWord, sizeof(uint), prior, false, ReadWord) ==
                MappedTextureSnapshotStatus.LiveGpuReservation && readCount == 0, "refuse live virtual overlap");

        PhysicalPageModule.RetireTextureGpuBacking(generation);

        Require(PhysicalPageModule.CaptureSampledTextureBacking(oldAlias, sizeof(uint), default, false, ReadWord,
                    allowRetiredPrivate: true) ==
                MappedTextureSnapshotStatus.HistoricalPhysicalOverlap && readCount == 0,
            "refuse historical physical overlap at another address");
        Require(PhysicalPageModule.MapAlias(recycledPage, otherBacking, PageSize), "remap to a fresh physical offset");

        var current = PhysicalPageModule.CaptureMappedBacking(recycledWord, sizeof(uint));
        *(uint*)(nuint)(otherBacking + wordOffset) = SourceValue;

        Require(PhysicalPageModule.CaptureSampledTextureBacking(recycledWord, sizeof(uint), prior, false, ReadWord) ==
                MappedTextureSnapshotStatus.MappingChanged && readCount == 0, "refuse a stale recorded mapping");
        Require(PhysicalPageModule.CaptureSampledTextureBacking(recycledWord, sizeof(uint), current, false, ReadWord) ==
                MappedTextureSnapshotStatus.Captured && readCount == 1, "read the exact replacement bytes");
        Require(PhysicalPageModule.CaptureSampledTextureBacking(recycledPage + PageSize - 2, sizeof(uint),
                    default, true, ReadWord) == MappedTextureSnapshotStatus.MappingUnavailable && readCount == 1,
            "refuse a view with only partial tracked coverage");
        Require(PhysicalPageModule.CaptureSampledTextureBacking(recycledPage, 2 * PageSize, default, false,
                    ReadWord, [(recycledWord, sizeof(uint))]) == MappedTextureSnapshotStatus.Captured && readCount == 2,
            "read a resident selection beside an unmapped mip");
        Require(PhysicalPageModule.CaptureSampledTextureBacking(recycledPage, 2 * PageSize, default, false,
                    ReadWord, [(recycledWord, sizeof(uint)), (recycledWord + 1, sizeof(uint))]) ==
                MappedTextureSnapshotStatus.MappingUnavailable && readCount == 2, "reject overlapping read ranges");

        Console.WriteLine("Texture CPU snapshot contracts passed with Windows physical remaps and exact bytes.");
    }

    private static void Require(bool condition, string contract)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"Texture GPU reservation contract failed to {contract}.");
        }
    }
}
