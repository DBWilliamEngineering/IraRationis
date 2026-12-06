// /*
//  * @file TextureTransferBacking.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Resources\TextureTransferBacking.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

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

    private static bool TryProveTextureTransferBacking(
        ResourceObject* source,
        ResourceObject* destination,
        out TextureTransferBackingProof? proof,
        out string reason,
        bool allowPrivateDestination = false)
    {
        proof = null;
        reason = "owned disjoint allocations";

        if (HasOwnedTextureBacking(resource: source) && HasOwnedTextureBacking(resource: destination))
        {
            return true; // Existing transfer admission checks the virtual extents.
        }

        var describePair = _describeTextureMappedBackingPair;

        if (describePair == null
            || !ResourceFootprint(
                description: source->Description,
                info: out var sourceFootprint)
            || !ResourceFootprint(
                description: destination->Description,
                info: out var destinationFootprint))
        {
            reason = "paired physical mapping provider or allocation footprint unavailable";

            return false;
        }

        (var from, var to) = describePair(
            arg1: source->Address,
            arg2: sourceFootprint.Size,
            arg3: destination->Address,
            arg4: destinationFootprint.Size);

        if (from.Status != MappedTransferBacking
            || !IsTransferDestinationAdmitted(
                sourceAddress: source->Address,
                sourceBytes: sourceFootprint.Size,
                source: from.Runs,
                destinationAddress: destination->Address,
                destinationBytes: destinationFootprint.Size,
                destination: to.Runs,
                kind: to.Status,
                allowPrivate: allowPrivateDestination,
                allowReserved: allowPrivateDestination))
        {
            var physicalMatch = to.Status == MappedTransferBacking
                ? CompareMappedBacking(
                        current: from.Runs,
                        previous: to.Runs)
                    .ToString()
                : "not-comparable";

            reason = $"source={from.Status}; destination={to.Status}; physicalMatch={physicalMatch}; "
                + $"owned={HasOwnedTextureBacking(resource: source)}/{HasOwnedTextureBacking(resource: destination)}";

            return false;
        }

        proof = new TextureTransferBackingProof(
            SourceAddress: source->Address,
            SourceBytes: sourceFootprint.Size,
            DestinationAddress: destination->Address,
            DestinationBytes: destinationFootprint.Size,
            SourceRuns: from.Runs,
            DestinationRuns: to.Runs,
            DestinationKind: to.Status);

        reason = to.Status switch
        {
            MappedTransferBacking => "verified disjoint tracked physical runs",
            PrivateTransferBacking => "mapped source and committed private destination (point-in-time)",
            var _ => "reserved destination; proof deferred until ordered submission"
        };

        return true;
    }

    private static bool IsTransferDestinationAdmitted(
        ulong sourceAddress,
        ulong sourceBytes,
        ImmutableArray<MappedBackingRun> source,
        ulong destinationAddress,
        ulong destinationBytes,
        ImmutableArray<MappedBackingRun> destination,
        string kind,
        bool allowPrivate,
        bool allowReserved)
    {
        if (sourceAddress == 0
            || destinationAddress == 0
            || sourceBytes == 0
            || destinationBytes == 0
            || sourceBytes > ulong.MaxValue - sourceAddress
            || destinationBytes > ulong.MaxValue - destinationAddress
            || (sourceAddress < destinationAddress + destinationBytes
                && destinationAddress < sourceAddress + sourceBytes))
        {
            return false;
        }

        if (kind == MappedTransferBacking)
        {
            return IsCompleteDisjointBacking(
                source: source,
                sourceBytes: sourceBytes,
                destination: destination,
                destinationBytes: destinationBytes);
        }

        if ((kind != PrivateTransferBacking || !allowPrivate) && (kind != ReservedTransferBacking || !allowReserved))
        {
            return false;
        }

        if (!CoversBacking(
                runs: source,
                bytes: sourceBytes)
            || destination.IsDefault
            || destination.Length != 1)
        {
            return false;
        }

        // This record is a virtual allocation range, not a mapped section range.
        var allocation = destination[index: 0];

        return allocation.SectionId != 0
            && allocation.SectionId <= destinationAddress
            && allocation.ByteOffset == destinationAddress - allocation.SectionId
            && allocation.ByteLength == destinationBytes;
    }

    private static bool IsCompleteDisjointBacking(
        ImmutableArray<MappedBackingRun> source,
        ulong sourceBytes,
        ImmutableArray<MappedBackingRun> destination,
        ulong destinationBytes)
    {
        return CoversBacking(
                runs: source,
                bytes: sourceBytes)
            && CoversBacking(
                runs: destination,
                bytes: destinationBytes)
            && CompareMappedBacking(
                current: source,
                previous: destination)
            == TextureBackingMatch.Different;
    }

    private static bool CoversBacking(
        ImmutableArray<MappedBackingRun> runs,
        ulong bytes)
    {
        return PhysicalBackingRanges.Covers(
            runs: runs,
            bytes: bytes);
    }

    private static bool IsTextureTransferBackingCurrent(
        ResourceObject* source,
        ResourceObject* destination,
        TextureTransferBackingProof proof)
    {
        return TryRefreshTextureTransferBacking(
            source: source,
            destination: destination,
            proof: proof,
            current: out var _);
    }

    private static bool TryRefreshTextureTransferBacking(
        ResourceObject* source,
        ResourceObject* destination,
        TextureTransferBackingProof proof,
        out TextureTransferBackingProof current)
    {
        current = proof;
        var describePair = _describeTextureMappedBackingPair;

        if (source->Address != proof.SourceAddress
            || destination->Address != proof.DestinationAddress
            || describePair == null)
        {
            return false;
        }

        (var from, var to) = describePair(
            arg1: proof.SourceAddress,
            arg2: proof.SourceBytes,
            arg3: proof.DestinationAddress,
            arg4: proof.DestinationBytes);

        var deferred = proof.DestinationKind == ReservedTransferBacking;
        var allowPrivate = deferred || proof.DestinationKind == PrivateTransferBacking;

        if (from.Status != MappedTransferBacking
            || !IsTransferDestinationAdmitted(
                sourceAddress: proof.SourceAddress,
                sourceBytes: proof.SourceBytes,
                source: from.Runs,
                destinationAddress: proof.DestinationAddress,
                destinationBytes: proof.DestinationBytes,
                destination: to.Runs,
                kind: to.Status,
                allowPrivate: allowPrivate,
                allowReserved: false)
            || CompareMappedBacking(
                current: from.Runs,
                previous: proof.SourceRuns)
            != TextureBackingMatch.Exact
            || (!deferred && to.Status != proof.DestinationKind)
            || (!deferred
                && !MatchesTransferDestination(
                    kind: proof.DestinationKind,
                    first: proof.DestinationRuns,
                    second: to.Runs))
            || (deferred
                && to.Status == PrivateTransferBacking
                && !proof
                    .DestinationRuns.AsSpan()
                    .SequenceEqual(other: to.Runs.AsSpan())))
        {
            Console.Error.WriteLine(
                value: $"[graphics] R20 submission backing unavailable/changed: source={from.Status}; "
                + $"destination={to.Status}; recordedDestination={proof.DestinationKind}; "
                + $"address=0x{proof.DestinationAddress:X}; bytes=0x{proof.DestinationBytes:X}.");

            return false;
        }

        if (deferred)
        {
            current = proof with { DestinationKind = to.Status, DestinationRuns = to.Runs };
        }

        return true;
    }

    private static bool MatchesTransferDestination(
        string kind,
        ImmutableArray<MappedBackingRun> first,
        ImmutableArray<MappedBackingRun> second)
    {
        return kind == MappedTransferBacking
            ? CompareMappedBacking(
                current: first,
                previous: second)
            == TextureBackingMatch.Exact
            : first
                .AsSpan()
                .SequenceEqual(other: second.AsSpan());
    }

    private static bool MatchesRegionDestinationProof(
        TextureTransferBackingProof? previous,
        TextureTransferBackingProof? current)
    {
        if (previous == null || current == null)
        {
            return previous == null && current == null;
        }

        return previous.DestinationAddress == current.DestinationAddress
            && previous.DestinationBytes == current.DestinationBytes
            && previous.DestinationKind == current.DestinationKind
            && MatchesTransferDestination(
                kind: previous.DestinationKind,
                first: previous.DestinationRuns,
                second: current.DestinationRuns);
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

        if (CompareMappedBacking(
                current: first,
                previous: first)
            != TextureBackingMatch.Exact
            || CompareMappedBacking(
                current: first,
                previous: separate)
            != TextureBackingMatch.Different
            || CompareMappedBacking(
                current: first,
                previous: differentSection)
            != TextureBackingMatch.Different
            || CompareMappedBacking(
                current: first,
                previous: overlap)
            != TextureBackingMatch.Overlap
            || CompareMappedBacking(
                current: contained,
                previous: first)
            != TextureBackingMatch.Overlap
            || CompareMappedBacking(
                current: first,
                previous: emptyRun)
            != TextureBackingMatch.Unavailable
            || CompareMappedBacking(
                current: zeroSection,
                previous: first)
            != TextureBackingMatch.Unavailable
            || CompareMappedBacking(
                current: overflow,
                previous: first)
            != TextureBackingMatch.Unavailable
            || CompareMappedBacking(
                current: default(ImmutableArray<(ulong SectionId, ulong ByteOffset, ulong ByteLength)>),
                previous: first)
            != TextureBackingMatch.Unavailable)
        {
            throw new InvalidOperationException(message: "Contiguous physical backing comparison contract failed.");
        }

        if (CompareMappedBacking(
                current: first,
                previous: split)
            != TextureBackingMatch.Exact
            || CompareMappedBacking(
                current: first,
                previous: reordered)
            != TextureBackingMatch.Overlap
            || CompareMappedBacking(
                current: first,
                previous: selfAlias)
            != TextureBackingMatch.Unavailable
            || CompareMappedBacking(
                current: first,
                previous: overflow)
            != TextureBackingMatch.Unavailable
            || !CoversBacking(
                runs: split,
                bytes: 64))
        {
            throw new InvalidOperationException(message: "R25 logical physical-run equivalence contract failed.");
        }

        if (!IsCompleteDisjointBacking(
                source: first,
                sourceBytes: 64,
                destination: separate,
                destinationBytes: 64)
            || IsCompleteDisjointBacking(
                source: first,
                sourceBytes: 64,
                destination: overlap,
                destinationBytes: 64)
            || IsCompleteDisjointBacking(
                source: first,
                sourceBytes: 65,
                destination: separate,
                destinationBytes: 64)
            || IsCompleteDisjointBacking(
                source: selfAlias,
                sourceBytes: 64,
                destination: separate,
                destinationBytes: 64)
            || IsCompleteDisjointBacking(
                source: default(ImmutableArray<MappedBackingRun>),
                sourceBytes: 64,
                destination: separate,
                destinationBytes: 64))
        {
            throw new InvalidOperationException(message: "R19 physical texture backing contracts failed.");
        }

        ImmutableArray<MappedBackingRun> privateRange = [(0x2000UL, 0x100UL, 64UL)];
        ImmutableArray<MappedBackingRun> wrongPrivateRange = [(0x2000UL, 0x101UL, 64UL)];

        if (!IsTransferDestinationAdmitted(
                sourceAddress: 0x1000,
                sourceBytes: 64,
                source: first,
                destinationAddress: 0x2100,
                destinationBytes: 64,
                destination: privateRange,
                kind: PrivateTransferBacking,
                allowPrivate: true,
                allowReserved: false)
            || IsTransferDestinationAdmitted(
                sourceAddress: 0x1000,
                sourceBytes: 64,
                source: first,
                destinationAddress: 0x2100,
                destinationBytes: 64,
                destination: privateRange,
                kind: PrivateTransferBacking,
                allowPrivate: false,
                allowReserved: false)
            || IsTransferDestinationAdmitted(
                sourceAddress: 0x1000,
                sourceBytes: 64,
                source: first,
                destinationAddress: 0x2100,
                destinationBytes: 64,
                destination: privateRange,
                kind: ReservedTransferBacking,
                allowPrivate: true,
                allowReserved: false)
            || !IsTransferDestinationAdmitted(
                sourceAddress: 0x1000,
                sourceBytes: 64,
                source: first,
                destinationAddress: 0x2100,
                destinationBytes: 64,
                destination: privateRange,
                kind: ReservedTransferBacking,
                allowPrivate: true,
                allowReserved: true)
            || IsTransferDestinationAdmitted(
                sourceAddress: 0x1000,
                sourceBytes: 64,
                source: first,
                destinationAddress: 0x2100,
                destinationBytes: 64,
                destination: wrongPrivateRange,
                kind: PrivateTransferBacking,
                allowPrivate: true,
                allowReserved: false)
            || IsTransferDestinationAdmitted(
                sourceAddress: 0x2100,
                sourceBytes: 64,
                source: first,
                destinationAddress: 0x2100,
                destinationBytes: 64,
                destination: privateRange,
                kind: PrivateTransferBacking,
                allowPrivate: true,
                allowReserved: false)
            || MatchesTransferDestination(
                kind: PrivateTransferBacking,
                first: privateRange,
                second: wrongPrivateRange))
        {
            throw new InvalidOperationException(message: "Mixed texture backing admission contracts failed.");
        }

        Console.WriteLine(value: "[graphics-probe] R19 disjoint physical texture backing contracts passed (CPU only).");

        Console.WriteLine(
            value: "[graphics-probe] Mixed texture backing and deferred destination contracts passed (CPU only).");
    }
}
