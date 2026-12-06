// /*
//  * @file ConsoleLinearTextureTransfer.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\ConsoleLinearTextureTransfer.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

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

    private static bool RejectConsoleLinearCopy(
        string reason)
    {
        Console.Error.WriteLine(value: $"[graphics] IRX-CONSOLE-LINEAR refused: {reason}.");

        return false;
    }

    private static bool TryRecordConsoleLinearTextureTransfer(
        nint self,
        nint destination,
        uint x,
        uint y,
        uint z,
        nint source,
        nint box)
    {
        if (z != 0
            || !TryReadLinearCopyLocation(
                address: source,
                location: out var from)
            || !TryReadLinearCopyLocation(
                address: destination,
                location: out var to)
            || !IsResource(value: from.Resource)
            || !IsResource(value: to.Resource)
            || from.Resource == to.Resource)
        {
            return false;
        }

        // Only the observed console encoding is admitted automatically. Other guest
        // encodings must establish their own ABI and storage semantics first.
        if (!IsExplicitLinearTexture(location: from) && !IsExplicitLinearTexture(location: to))
        {
            return false;
        }

        var region = default(LinearCopyBox);

        if (box != 0
            && !TryReadLinearCopyBox(
                address: box,
                box: out region))
        {
            return RejectConsoleLinearCopy(reason: "source box unreadable");
        }

        return TryRecordLinearTransfer(
                self: self,
                from: from,
                destination: to,
                region: region,
                coordinateX: x,
                coordinateY: y,
                fullSource: box == 0,
                wholeResource: false,
                consoleLinear: true)
            || RejectConsoleLinearCopy(reason: "unsupported location, format, layout, extent or CPU ownership");
    }

    private static bool IsExplicitLinearTexture(
        LinearCopyLocation location)
    {
        return location.Kind == CopySubresourceLocation
            && ((ResourceObject*)location.Resource)->Description.Layout == ScarlettExplicitLinearLayout;
    }

    private static bool IsGuestLinearCpuResource(
        LinearCopyLocation location,
        ResourceObject* resource)
    {
        var description = resource->Description;

        if (resource->Address == 0
            || description.SampleCount != 1
            || description.SampleQuality != 0
            || Volatile.Read(location: ref resource->HostWriterQueue) != 0)
        {
            return false;
        }

        if (location.Kind == CopyPlacedFootprintLocation)
        {
            // A mirrored or GPU-produced buffer is not a proven CPU upload/readback source.
            return description.Dimension == 1
                && description.Layout == 1
                && description.Flags == 0
                && resource->HostResource == 0;
        }

        if (location.Kind != CopySubresourceLocation
            || description.Dimension != 3
            || description.Layout is not (1 or ScarlettExplicitLinearLayout)
            || (description.Flags & ~ScarlettLinearAllocationFlags) != 0)
        {
            return false;
        }

        lock (TextureSubresourceWriterGate)
        {
            var key = ((nint)resource, resource->Generation);

            // CPU-origin mirrors retain a missing writer and are refreshed by the existing
            // sampled texture upload path. GPU producers, partial and diagnostic data are
            // never eligible for a CPU copy, even when the GPU flags are absent.
            return Volatile.Read(location: ref resource->HostWriterQueue) == 0
                && !ColorSubresourceWriters.ContainsKey(key: key)
                && !PendingRegionImages.ContainsKey(key: key)
                && !DecorationDiagnosticWriters.ContainsKey(key: key)
                && !CompletedDepthPlanes.ContainsKey(key: key)
                && !CompletedStencilPlanes.ContainsKey(key: key);
        }
    }

    private static bool TryCaptureGuestLinearBacking(
        nint sourceValue,
        nint destinationValue,
        out GuestLinearBackingProof proof)
    {
        proof = default(GuestLinearBackingProof);

        if (!IsResource(value: sourceValue) || !IsResource(value: destinationValue) || sourceValue == destinationValue)
        {
            return false;
        }

        var source = (ResourceObject*)sourceValue;
        var destination = (ResourceObject*)destinationValue;

        if (!ResourceFootprint(
                description: source->Description,
                info: out var sourceFootprint)
            || !ResourceFootprint(
                description: destination->Description,
                info: out var destinationFootprint))
        {
            return false;
        }

        // Borrowed buffers promise their logical length, not allocator rounding.
        var sourceBytes = source->Description.Dimension == 1
            ? source->Description.Width
            : sourceFootprint.Size;

        var destinationBytes = destination->Description.Dimension == 1
            ? destination->Description.Width
            : destinationFootprint.Size;

        return TryCaptureGuestLinearBacking(
            source: source,
            sourceBytes: sourceBytes,
            destination: destination,
            destinationBytes: destinationBytes,
            proof: out proof);
    }

    private static bool TryCaptureGuestLinearBacking(
        ResourceObject* source,
        ulong sourceBytes,
        ResourceObject* destination,
        ulong destinationBytes,
        out GuestLinearBackingProof proof)
    {
        proof = default(GuestLinearBackingProof);
        var sourceAddress = source->Address;
        var destinationAddress = destination->Address;

        if (!AreDisjointGuestLinearRanges(
                first: sourceAddress,
                firstBytes: sourceBytes,
                second: destinationAddress,
                secondBytes: destinationBytes))
        {
            return RejectConsoleLinearCopy(reason: "invalid or overlapping virtual allocation ranges");
        }

        lock (GpuWritableBackingGate)
        {
            if (_gpuWritableBackingHistoryIncomplete)
            {
                return RejectConsoleLinearCopy(reason: "GPU-writable backing history is incomplete");
            }

            if (HasGpuWritableBackingOverlap(
                    address: sourceAddress,
                    bytes: sourceBytes))
            {
                return RejectConsoleLinearCopy(
                    reason: $"source overlaps GPU-writable backing history: "
                    + $"address=0x{sourceAddress:X}; bytes={sourceBytes}");
            }

            if (HasGpuWritableBackingOverlap(
                    address: destinationAddress,
                    bytes: destinationBytes))
            {
                return RejectConsoleLinearCopy(
                    reason: $"destination overlaps GPU-writable backing history: "
                    + $"address=0x{destinationAddress:X}; bytes={destinationBytes}");
            }
        }

        if (HasOwnedTextureBacking(resource: source) && HasOwnedTextureBacking(resource: destination))
        {
            proof = new GuestLinearBackingProof(
                SourceAddress: sourceAddress,
                SourceBytes: sourceBytes,
                SourceKind: OwnedLinearBacking,
                SourceRuns: [],
                DestinationAddress: destinationAddress,
                DestinationBytes: destinationBytes,
                DestinationKind: OwnedLinearBacking,
                DestinationRuns: []);

            return true;
        }

        var describe = _describeTextureMappedBackingPair;

        if (describe == null)
        {
            return RejectConsoleLinearCopy(reason: "physical backing provider unavailable for borrowed allocation");
        }

        (var from, var to) = describe(
            arg1: sourceAddress,
            arg2: sourceBytes,
            arg3: destinationAddress,
            arg4: destinationBytes);

        if (!IsCommittedGuestLinearBacking(
                address: sourceAddress,
                bytes: sourceBytes,
                kind: from.Status,
                runs: from.Runs)
            || !IsCommittedGuestLinearBacking(
                address: destinationAddress,
                bytes: destinationBytes,
                kind: to.Status,
                runs: to.Runs)
            || (from.Status == MappedTransferBacking
                && to.Status == MappedTransferBacking
                && CompareMappedBacking(
                    current: from.Runs,
                    previous: to.Runs)
                != TextureBackingMatch.Different))
        {
            Console.Error.WriteLine(
                value: $"[graphics] IRX-CONSOLE-LINEAR backing refused: source={from.Status}; "
                + $"destination={to.Status}; sourceAddress=0x{sourceAddress:X}; "
                + $"destinationAddress=0x{destinationAddress:X}.");

            return false;
        }

        proof = new GuestLinearBackingProof(
            SourceAddress: sourceAddress,
            SourceBytes: sourceBytes,
            SourceKind: from.Status,
            SourceRuns: from.Runs,
            DestinationAddress: destinationAddress,
            DestinationBytes: destinationBytes,
            DestinationKind: to.Status,
            DestinationRuns: to.Runs);

        return true;
    }

    private static bool AreDisjointGuestLinearRanges(
        ulong first,
        ulong firstBytes,
        ulong second,
        ulong secondBytes)
    {
        return first != 0
            && second != 0
            && firstBytes != 0
            && secondBytes != 0
            && firstBytes <= ulong.MaxValue - first
            && secondBytes <= ulong.MaxValue - second
            && (first + firstBytes <= second || second + secondBytes <= first);
    }

    private static bool IsCommittedGuestLinearBacking(
        ulong address,
        ulong bytes,
        string kind,
        ImmutableArray<BackingRun> runs)
    {
        if (kind == MappedTransferBacking)
        {
            return CoversBacking(
                runs: runs,
                bytes: bytes);
        }

        if (kind != PrivateTransferBacking || runs.IsDefault || runs.Length != 1)
        {
            return false;
        }

        var allocation = runs[index: 0];

        return allocation.SectionId != 0
            && allocation.SectionId <= address
            && allocation.ByteOffset == address - allocation.SectionId
            && allocation.ByteLength == bytes;
    }

    private static bool IsGuestLinearBackingCurrent(
        LinearTextureTransfer transfer)
    {
        if (transfer.GuestBacking is not { } recorded
            || !IsResource(value: transfer.Source.Resource)
            || !IsResource(value: transfer.Destination.Resource))
        {
            return false;
        }

        var source = (ResourceObject*)transfer.Source.Resource;
        var destination = (ResourceObject*)transfer.Destination.Resource;

        return source->Generation == transfer.SourceSurface.Generation
            && destination->Generation == transfer.DestinationSurface.Generation
            && IsGuestLinearCpuResource(
                location: transfer.Source,
                resource: source)
            && IsGuestLinearCpuResource(
                location: transfer.Destination,
                resource: destination)
            && TryCaptureGuestLinearBacking(
                source: source,
                sourceBytes: recorded.SourceBytes,
                destination: destination,
                destinationBytes: recorded.DestinationBytes,
                proof: out var current)
            && recorded.SourceAddress == current.SourceAddress
            && recorded.SourceBytes == current.SourceBytes
            && recorded.DestinationAddress == current.DestinationAddress
            && recorded.DestinationBytes == current.DestinationBytes
            && recorded.SourceKind == current.SourceKind
            && recorded.DestinationKind == current.DestinationKind
            && MatchesTransferDestination(
                kind: recorded.SourceKind,
                first: recorded.SourceRuns,
                second: current.SourceRuns)
            && MatchesTransferDestination(
                kind: recorded.DestinationKind,
                first: recorded.DestinationRuns,
                second: current.DestinationRuns);
    }
}
