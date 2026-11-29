// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Immutable;
using IraRationis.Graphics.Diagnostics.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using MappedBackingRun = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static bool TryProveTextureTransferBacking(ResourceObject* source, ResourceObject* destination,
        out TextureTransferBackingProof? proof, out string reason)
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

        if (from.Status != "complete" || to.Status != "complete" ||
            !IsCompleteDisjointBacking(from.Runs, sourceFootprint.Size, to.Runs, destinationFootprint.Size))
        {
            reason = $"source={from.Status}; destination={to.Status}; " +
                     $"physicalMatch={CompareMappedBacking(from.Runs, to.Runs)}; " +
                     $"owned={HasOwnedTextureBacking(source)}/{HasOwnedTextureBacking(destination)}";
            return false;
        }

        proof = new TextureTransferBackingProof(source->Address, sourceFootprint.Size,
            destination->Address, destinationFootprint.Size, from.Runs, to.Runs);
        reason = "verified disjoint tracked physical runs";

        return true;
    }

    private static bool IsCompleteDisjointBacking(ImmutableArray<MappedBackingRun> source, ulong sourceBytes,
        ImmutableArray<MappedBackingRun> destination, ulong destinationBytes)
    {
        return CoversBacking(source, sourceBytes) && CoversBacking(destination, destinationBytes) &&
               CompareMappedBacking(source, destination) == TextureBackingMatch.Different;
    }

    private static bool CoversBacking(ImmutableArray<MappedBackingRun> runs, ulong bytes)
    {
        if (bytes == 0 || runs.IsDefaultOrEmpty)
        {
            return false;
        }

        var remaining = bytes;

        for (var index = 0; index < runs.Length; index++)
        {
            var run = runs[index];
            if (run.SectionId == 0 || run.ByteLength == 0 || run.ByteLength > remaining ||
                run.ByteLength > ulong.MaxValue - run.ByteOffset)
            {
                return false;
            }

            for (var earlier = 0; earlier < index; earlier++)
            {
                var prior = runs[earlier];
                if (run.SectionId == prior.SectionId && run.ByteOffset < prior.ByteOffset + prior.ByteLength &&
                    prior.ByteOffset < run.ByteOffset + run.ByteLength)
                {
                    return false; // Self-aliasing is not a one-to-one backing.
                }
            }

            remaining -= run.ByteLength;
        }

        return remaining == 0;
    }

    private static bool IsTextureTransferBackingCurrent(ResourceObject* source, ResourceObject* destination,
        TextureTransferBackingProof proof)
    {
        var describePair = _describeTextureMappedBackingPair;
        if (source->Address != proof.SourceAddress || destination->Address != proof.DestinationAddress ||
            describePair == null)
        {
            return false;
        }

        var (from, to) = describePair(proof.SourceAddress, proof.SourceBytes,
            proof.DestinationAddress, proof.DestinationBytes);

        if (from.Status != "complete" || to.Status != "complete")
        {
            Console.Error.WriteLine($"[graphics] R20 submission backing unavailable: source={from.Status}; destination={to.Status}.");
            return false;
        }

        return IsCompleteDisjointBacking(from.Runs, proof.SourceBytes, to.Runs, proof.DestinationBytes) &&
               CompareMappedBacking(from.Runs, proof.SourceRuns) == TextureBackingMatch.Exact &&
               CompareMappedBacking(to.Runs, proof.DestinationRuns) == TextureBackingMatch.Exact;
    }

    private static void VerifyTextureTransferBackingContracts()
    {
        ImmutableArray<MappedBackingRun> first = [(1UL, 0UL, 64UL)];
        ImmutableArray<MappedBackingRun> separate = [(1UL, 64UL, 64UL)];
        ImmutableArray<MappedBackingRun> overlap = [(1UL, 32UL, 64UL)];
        ImmutableArray<MappedBackingRun> selfAlias = [(1UL, 0UL, 32UL), (1UL, 0UL, 32UL)];

        if (!IsCompleteDisjointBacking(first, 64, separate, 64) ||
            IsCompleteDisjointBacking(first, 64, overlap, 64) ||
            IsCompleteDisjointBacking(first, 65, separate, 64) ||
            IsCompleteDisjointBacking(selfAlias, 64, separate, 64) ||
            IsCompleteDisjointBacking(default, 64, separate, 64))
        {
            throw new InvalidOperationException("R19 physical texture backing contracts failed.");
        }

        Console.WriteLine("[graphics-probe] R19 disjoint physical texture backing contracts passed (CPU only).");
    }
}
