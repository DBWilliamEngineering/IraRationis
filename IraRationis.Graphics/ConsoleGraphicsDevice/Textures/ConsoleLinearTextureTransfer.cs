/*
 * @file ConsoleLinearTextureTransfer.cs
 * @description Admits CPU-authoritative Scarlett explicit-linear transfers with ordered backing checks.
 * @author Damon William
 * @date 2026-12-03
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Collections.Immutable;
using IraRationis.Graphics.Diagnostics.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using BackingRun = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const uint ScarlettExplicitLinearLayout = 0x100;
    private const uint ScarlettLinearAllocationFlags = 0x300000;
    private const uint CopySubresourceLocation = 0;
    private const uint CopyPlacedFootprintLocation = 1;
    private const string OwnedLinearBacking = "owned";

    private static bool RejectConsoleLinearCopy(string reason)
    {
        Console.Error.WriteLine($"[graphics] IRX-CONSOLE-LINEAR refused: {reason}.");

        return false;
    }

    private static bool TryRecordConsoleLinearTextureTransfer(nint self, nint destination, uint x, uint y,
        uint z, nint source, nint box)
    {
        if (z != 0 || !TryReadLinearCopyLocation(source, out var from) ||
            !TryReadLinearCopyLocation(destination, out var to) || !IsResource(from.Resource) ||
            !IsResource(to.Resource) || from.Resource == to.Resource)
        {
            return false;
        }

        // Only the observed console encoding is admitted automatically. Other guest
        // encodings must establish their own ABI and storage semantics first.
        if (!IsExplicitLinearTexture(from) && !IsExplicitLinearTexture(to))
        {
            return false;
        }

        var region = default(LinearCopyBox);

        if (box != 0 && !TryReadLinearCopyBox(box, out region))
        {
            return RejectConsoleLinearCopy("source box unreadable");
        }

        return TryRecordLinearTransfer(self, from, to, region, x, y, box == 0, false, consoleLinear: true) ||
               RejectConsoleLinearCopy("unsupported location, format, layout, extent or CPU ownership");
    }

    private static bool IsExplicitLinearTexture(LinearCopyLocation location)
    {
        return location.Kind == CopySubresourceLocation &&
               ((ResourceObject*)location.Resource)->Description.Layout == ScarlettExplicitLinearLayout;
    }

    private static bool IsGuestLinearCpuResource(LinearCopyLocation location, ResourceObject* resource)
    {
        var description = resource->Description;

        if (resource->Address == 0 || description.SampleCount != 1 || description.SampleQuality != 0 ||
            Volatile.Read(ref resource->HostWriterQueue) != 0)
        {
            return false;
        }

        if (location.Kind == CopyPlacedFootprintLocation)
        {
            // A mirrored or GPU-produced buffer is not a proven CPU upload/readback source.
            return description.Dimension == 1 && description.Layout == 1 && description.Flags == 0 &&
                   resource->HostResource == 0;
        }

        if (location.Kind != CopySubresourceLocation || description.Dimension != 3 ||
            description.Layout is not (1 or ScarlettExplicitLinearLayout) ||
            (description.Flags & ~ScarlettLinearAllocationFlags) != 0)
        {
            return false;
        }

        lock (TextureSubresourceWriterGate)
        {
            var key = ((nint)resource, resource->Generation);

            // CPU-origin mirrors retain a missing writer and are refreshed by the existing
            // sampled texture upload path. GPU producers, partial and diagnostic data are
            // never eligible for a CPU copy, even when the GPU flags are absent.
            return Volatile.Read(ref resource->HostWriterQueue) == 0 &&
                   !ColorSubresourceWriters.ContainsKey(key) && !PendingRegionImages.ContainsKey(key) &&
                   !DecorationDiagnosticWriters.ContainsKey(key) && !CompletedDepthPlanes.ContainsKey(key) &&
                   !CompletedStencilPlanes.ContainsKey(key);
        }
    }

    private static bool TryCaptureGuestLinearBacking(nint sourceValue, nint destinationValue,
        out GuestLinearBackingProof proof)
    {
        proof = default;

        if (!IsResource(sourceValue) || !IsResource(destinationValue) || sourceValue == destinationValue)
        {
            return false;
        }

        var source = (ResourceObject*)sourceValue;
        var destination = (ResourceObject*)destinationValue;

        if (!ResourceFootprint(source->Description, out var sourceFootprint) ||
            !ResourceFootprint(destination->Description, out var destinationFootprint))
        {
            return false;
        }

        // Borrowed buffers promise their logical length, not allocator rounding.
        var sourceBytes = source->Description.Dimension == 1 ? source->Description.Width : sourceFootprint.Size;
        var destinationBytes = destination->Description.Dimension == 1 ? destination->Description.Width :
            destinationFootprint.Size;
        return TryCaptureGuestLinearBacking(source, sourceBytes, destination, destinationBytes, out proof);
    }

    private static bool TryCaptureGuestLinearBacking(ResourceObject* source, ulong sourceBytes,
        ResourceObject* destination, ulong destinationBytes, out GuestLinearBackingProof proof)
    {
        proof = default;
        var sourceAddress = source->Address;
        var destinationAddress = destination->Address;

        if (!AreDisjointGuestLinearRanges(sourceAddress, sourceBytes, destinationAddress, destinationBytes))
        {
            return RejectConsoleLinearCopy("invalid or overlapping virtual allocation ranges");
        }

        lock (GpuWritableBackingGate)
        {
            if (_gpuWritableBackingHistoryIncomplete)
            {
                return RejectConsoleLinearCopy("GPU-writable backing history is incomplete");
            }

            if (HasGpuWritableBackingOverlap(sourceAddress, sourceBytes))
            {
                return RejectConsoleLinearCopy($"source overlaps GPU-writable backing history: " +
                                               $"address=0x{sourceAddress:X}; bytes={sourceBytes}");
            }

            if (HasGpuWritableBackingOverlap(destinationAddress, destinationBytes))
            {
                return RejectConsoleLinearCopy($"destination overlaps GPU-writable backing history: " +
                                               $"address=0x{destinationAddress:X}; bytes={destinationBytes}");
            }
        }

        if (HasOwnedTextureBacking(source) && HasOwnedTextureBacking(destination))
        {
            proof = new GuestLinearBackingProof(sourceAddress, sourceBytes, OwnedLinearBacking, [],
                destinationAddress, destinationBytes, OwnedLinearBacking, []);

            return true;
        }

        var describe = _describeTextureMappedBackingPair;

        if (describe == null)
        {
            return RejectConsoleLinearCopy("physical backing provider unavailable for borrowed allocation");
        }

        var (from, to) = describe(sourceAddress, sourceBytes, destinationAddress, destinationBytes);

        if (!IsCommittedGuestLinearBacking(sourceAddress, sourceBytes, from.Status, from.Runs) ||
            !IsCommittedGuestLinearBacking(destinationAddress, destinationBytes, to.Status, to.Runs) ||
            (from.Status == MappedTransferBacking && to.Status == MappedTransferBacking &&
             CompareMappedBacking(from.Runs, to.Runs) != TextureBackingMatch.Different))
        {
            Console.Error.WriteLine($"[graphics] IRX-CONSOLE-LINEAR backing refused: source={from.Status}; " +
                                    $"destination={to.Status}; sourceAddress=0x{sourceAddress:X}; " +
                                    $"destinationAddress=0x{destinationAddress:X}.");

            return false;
        }

        proof = new GuestLinearBackingProof(sourceAddress, sourceBytes, from.Status, from.Runs,
            destinationAddress, destinationBytes, to.Status, to.Runs);

        return true;
    }

    private static bool AreDisjointGuestLinearRanges(ulong first, ulong firstBytes, ulong second, ulong secondBytes)
    {
        return first != 0 && second != 0 && firstBytes != 0 && secondBytes != 0 &&
               firstBytes <= ulong.MaxValue - first && secondBytes <= ulong.MaxValue - second &&
               (first + firstBytes <= second || second + secondBytes <= first);
    }

    private static bool IsCommittedGuestLinearBacking(ulong address, ulong bytes, string kind,
        ImmutableArray<BackingRun> runs)
    {
        if (kind == MappedTransferBacking)
        {
            return CoversBacking(runs, bytes);
        }

        if (kind != PrivateTransferBacking || runs.IsDefault || runs.Length != 1)
        {
            return false;
        }

        var allocation = runs[0];

        return allocation.SectionId != 0 && allocation.SectionId <= address &&
               allocation.ByteOffset == address - allocation.SectionId && allocation.ByteLength == bytes;
    }

    private static bool IsGuestLinearBackingCurrent(LinearTextureTransfer transfer)
    {
        if (transfer.GuestBacking is not { } recorded ||
            !IsResource(transfer.Source.Resource) || !IsResource(transfer.Destination.Resource))
        {
            return false;
        }

        var source = (ResourceObject*)transfer.Source.Resource;
        var destination = (ResourceObject*)transfer.Destination.Resource;

        return source->Generation == transfer.SourceSurface.Generation &&
               destination->Generation == transfer.DestinationSurface.Generation &&
               IsGuestLinearCpuResource(transfer.Source, source) &&
               IsGuestLinearCpuResource(transfer.Destination, destination) &&
               TryCaptureGuestLinearBacking(source, recorded.SourceBytes, destination, recorded.DestinationBytes,
                   out var current) &&
               recorded.SourceAddress == current.SourceAddress && recorded.SourceBytes == current.SourceBytes &&
               recorded.DestinationAddress == current.DestinationAddress &&
               recorded.DestinationBytes == current.DestinationBytes &&
               recorded.SourceKind == current.SourceKind && recorded.DestinationKind == current.DestinationKind &&
               MatchesTransferDestination(recorded.SourceKind, recorded.SourceRuns, current.SourceRuns) &&
               MatchesTransferDestination(recorded.DestinationKind, recorded.DestinationRuns, current.DestinationRuns);
    }
}
