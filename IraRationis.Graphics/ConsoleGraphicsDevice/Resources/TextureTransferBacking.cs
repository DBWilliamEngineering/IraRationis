// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Immutable;
using IraRationis.Graphics.Diagnostics.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using MappedBackingRun = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const string MappedTransferBacking = "complete";
    private const string PrivateTransferBacking = "private-committed";
    private const string ReservedTransferBacking = "reserved-destination";

    private static bool TryProveTextureTransferBacking(ResourceObject* source, ResourceObject* destination,
        out TextureTransferBackingProof? proof, out string reason, bool allowPrivateDestination = false)
    {
        proof = null;
        reason = "owned disjoint allocations";

        if (HasOwnedTextureBacking(source) && HasOwnedTextureBacking(destination))
        {
            return true; // Existing transfer admission checks the virtual extents.
        }

        var describePair = _describeTextureMappedBackingPair;

        if (describePair == null ||
            !ResourceFootprint(source->Description, out var sourceFootprint) ||
            !ResourceFootprint(destination->Description, out var destinationFootprint))
        {
            reason = "paired physical mapping provider or allocation footprint unavailable";

            return false;
        }

        var (from, to) = describePair(source->Address, sourceFootprint.Size,
            destination->Address, destinationFootprint.Size);

        if (from.Status != MappedTransferBacking ||
            !IsTransferDestinationAdmitted(source->Address, sourceFootprint.Size, from.Runs,
                destination->Address, destinationFootprint.Size, to.Runs, to.Status,
                allowPrivateDestination, allowPrivateDestination))
        {
            var physicalMatch = to.Status == MappedTransferBacking
                ? CompareMappedBacking(from.Runs, to.Runs).ToString()
                : "not-comparable";
            reason = $"source={from.Status}; destination={to.Status}; physicalMatch={physicalMatch}; " +
                     $"owned={HasOwnedTextureBacking(source)}/{HasOwnedTextureBacking(destination)}";

            return false;
        }

        proof = new TextureTransferBackingProof(source->Address, sourceFootprint.Size,
            destination->Address, destinationFootprint.Size, from.Runs, to.Runs, to.Status);
        reason = to.Status switch
        {
            MappedTransferBacking => "verified disjoint tracked physical runs",
            PrivateTransferBacking => "mapped source and committed private destination (point-in-time)",
            _ => "reserved destination; proof deferred until ordered submission"
        };

        return true;
    }

    private static bool IsTransferDestinationAdmitted(ulong sourceAddress, ulong sourceBytes,
        ImmutableArray<MappedBackingRun> source, ulong destinationAddress, ulong destinationBytes,
        ImmutableArray<MappedBackingRun> destination, string kind, bool allowPrivate, bool allowReserved)
    {
        if (sourceAddress == 0 || destinationAddress == 0 || sourceBytes == 0 || destinationBytes == 0 ||
            sourceBytes > ulong.MaxValue - sourceAddress || destinationBytes > ulong.MaxValue - destinationAddress ||
            (sourceAddress < destinationAddress + destinationBytes &&
             destinationAddress < sourceAddress + sourceBytes))
        {
            return false;
        }

        if (kind == MappedTransferBacking)
        {
            return IsCompleteDisjointBacking(source, sourceBytes, destination, destinationBytes);
        }

        if ((kind != PrivateTransferBacking || !allowPrivate) &&
            (kind != ReservedTransferBacking || !allowReserved))
        {
            return false;
        }

        if (!CoversBacking(source, sourceBytes) || destination.IsDefault || destination.Length != 1)
        {
            return false;
        }

        // This record is a virtual allocation range, not a mapped section range.
        var allocation = destination[0];

        return allocation.SectionId != 0 && allocation.SectionId <= destinationAddress &&
               allocation.ByteOffset == destinationAddress - allocation.SectionId &&
               allocation.ByteLength == destinationBytes;
    }

    private static bool IsCompleteDisjointBacking(ImmutableArray<MappedBackingRun> source, ulong sourceBytes,
        ImmutableArray<MappedBackingRun> destination, ulong destinationBytes)
    {
        return CoversBacking(source, sourceBytes) && CoversBacking(destination, destinationBytes) &&
               CompareMappedBacking(source, destination) == TextureBackingMatch.Different;
    }

    private static bool CoversBacking(ImmutableArray<MappedBackingRun> runs, ulong bytes)
    {
        return PhysicalBackingRanges.Covers(runs, bytes);
    }

    private static bool IsTextureTransferBackingCurrent(ResourceObject* source, ResourceObject* destination,
        TextureTransferBackingProof proof)
    {
        return TryRefreshTextureTransferBacking(source, destination, proof, out _);
    }

    private static bool TryRefreshTextureTransferBacking(ResourceObject* source, ResourceObject* destination,
        TextureTransferBackingProof proof, out TextureTransferBackingProof current)
    {
        current = proof;
        var describePair = _describeTextureMappedBackingPair;

        if (source->Address != proof.SourceAddress || destination->Address != proof.DestinationAddress ||
            describePair == null)
        {
            return false;
        }

        var (from, to) = describePair(proof.SourceAddress, proof.SourceBytes,
            proof.DestinationAddress, proof.DestinationBytes);

        var deferred = proof.DestinationKind == ReservedTransferBacking;
        var allowPrivate = deferred || proof.DestinationKind == PrivateTransferBacking;

        if (from.Status != MappedTransferBacking ||
            !IsTransferDestinationAdmitted(proof.SourceAddress, proof.SourceBytes, from.Runs,
                proof.DestinationAddress, proof.DestinationBytes, to.Runs, to.Status, allowPrivate, false) ||
            CompareMappedBacking(from.Runs, proof.SourceRuns) != TextureBackingMatch.Exact ||
            (!deferred && to.Status != proof.DestinationKind) ||
            (!deferred && !MatchesTransferDestination(proof.DestinationKind, proof.DestinationRuns, to.Runs)) ||
            (deferred && to.Status == PrivateTransferBacking &&
             !proof.DestinationRuns.AsSpan().SequenceEqual(to.Runs.AsSpan())))
        {
            Console.Error.WriteLine(
                $"[graphics] R20 submission backing unavailable/changed: source={from.Status}; " +
                $"destination={to.Status}; recordedDestination={proof.DestinationKind}; " +
                $"address=0x{proof.DestinationAddress:X}; bytes=0x{proof.DestinationBytes:X}.");

            return false;
        }

        if (deferred)
        {
            current = proof with { DestinationKind = to.Status, DestinationRuns = to.Runs };
        }

        return true;
    }

    private static bool MatchesTransferDestination(string kind, ImmutableArray<MappedBackingRun> first,
        ImmutableArray<MappedBackingRun> second)
    {
        return kind == MappedTransferBacking
            ? CompareMappedBacking(first, second) == TextureBackingMatch.Exact
            : first.AsSpan().SequenceEqual(second.AsSpan());
    }

    private static bool MatchesRegionDestinationProof(TextureTransferBackingProof? previous,
        TextureTransferBackingProof? current)
    {
        if (previous == null || current == null)
        {
            return previous == null && current == null;
        }

        return previous.DestinationAddress == current.DestinationAddress &&
               previous.DestinationBytes == current.DestinationBytes &&
               previous.DestinationKind == current.DestinationKind &&
               MatchesTransferDestination(previous.DestinationKind, previous.DestinationRuns, current.DestinationRuns);
    }

    private static void VerifyTextureTransferBackingContracts()
    {
        PhysicalBackingEpochContracts.Verify();

        ImmutableArray<MappedBackingRun> first = [(1UL, 0UL, 64UL)];
        ImmutableArray<MappedBackingRun> separate = [(1UL, 64UL, 64UL)];
        ImmutableArray<MappedBackingRun> overlap = [(1UL, 32UL, 64UL)];
        ImmutableArray<MappedBackingRun> selfAlias = [(1UL, 0UL, 32UL), (1UL, 0UL, 32UL)];
        ImmutableArray<MappedBackingRun> split = [(1UL, 0UL, 16UL), (1UL, 16UL, 48UL)];
        ImmutableArray<MappedBackingRun> reordered = [(1UL, 16UL, 48UL), (1UL, 0UL, 16UL)];
        ImmutableArray<MappedBackingRun> overflow = [(1UL, ulong.MaxValue, 2UL)];
        ImmutableArray<MappedBackingRun> emptyRun = [(1UL, 0UL, 0UL)];
        ImmutableArray<MappedBackingRun> zeroSection = [(0UL, 0UL, 64UL)];
        ImmutableArray<MappedBackingRun> differentSection = [(2UL, 0UL, 64UL)];
        ImmutableArray<MappedBackingRun> contained = [(1UL, 16UL, 16UL)];

        if (CompareMappedBacking(first, first) != TextureBackingMatch.Exact ||
            CompareMappedBacking(first, separate) != TextureBackingMatch.Different ||
            CompareMappedBacking(first, differentSection) != TextureBackingMatch.Different ||
            CompareMappedBacking(first, overlap) != TextureBackingMatch.Overlap ||
            CompareMappedBacking(contained, first) != TextureBackingMatch.Overlap ||
            CompareMappedBacking(first, emptyRun) != TextureBackingMatch.Unavailable ||
            CompareMappedBacking(zeroSection, first) != TextureBackingMatch.Unavailable ||
            CompareMappedBacking(overflow, first) != TextureBackingMatch.Unavailable ||
            CompareMappedBacking(default, first) != TextureBackingMatch.Unavailable)
        {
            throw new InvalidOperationException("Contiguous physical backing comparison contract failed.");
        }

        if (CompareMappedBacking(first, split) != TextureBackingMatch.Exact ||
            CompareMappedBacking(first, reordered) != TextureBackingMatch.Overlap ||
            CompareMappedBacking(first, selfAlias) != TextureBackingMatch.Unavailable ||
            CompareMappedBacking(first, overflow) != TextureBackingMatch.Unavailable ||
            !CoversBacking(split, 64))
        {
            throw new InvalidOperationException("R25 logical physical-run equivalence contract failed.");
        }

        if (!IsCompleteDisjointBacking(first, 64, separate, 64) ||
            IsCompleteDisjointBacking(first, 64, overlap, 64) ||
            IsCompleteDisjointBacking(first, 65, separate, 64) ||
            IsCompleteDisjointBacking(selfAlias, 64, separate, 64) ||
            IsCompleteDisjointBacking(default, 64, separate, 64))
        {
            throw new InvalidOperationException("R19 physical texture backing contracts failed.");
        }

        ImmutableArray<MappedBackingRun> privateRange = [(0x2000UL, 0x100UL, 64UL)];
        ImmutableArray<MappedBackingRun> wrongPrivateRange = [(0x2000UL, 0x101UL, 64UL)];

        if (!IsTransferDestinationAdmitted(0x1000, 64, first, 0x2100, 64, privateRange,
                PrivateTransferBacking, true, false) ||
            IsTransferDestinationAdmitted(0x1000, 64, first, 0x2100, 64, privateRange,
                PrivateTransferBacking, false, false) ||
            IsTransferDestinationAdmitted(0x1000, 64, first, 0x2100, 64, privateRange,
                ReservedTransferBacking, true, false) ||
            !IsTransferDestinationAdmitted(0x1000, 64, first, 0x2100, 64, privateRange,
                ReservedTransferBacking, true, true) ||
            IsTransferDestinationAdmitted(0x1000, 64, first, 0x2100, 64, wrongPrivateRange,
                PrivateTransferBacking, true, false) ||
            IsTransferDestinationAdmitted(0x2100, 64, first, 0x2100, 64, privateRange,
                PrivateTransferBacking, true, false) ||
            MatchesTransferDestination(PrivateTransferBacking, privateRange, wrongPrivateRange))
        {
            throw new InvalidOperationException("Mixed texture backing admission contracts failed.");
        }

        Console.WriteLine("[graphics-probe] R19 disjoint physical texture backing contracts passed (CPU only).");
        Console.WriteLine(
            "[graphics-probe] Mixed texture backing and deferred destination contracts passed (CPU only).");
    }
}
