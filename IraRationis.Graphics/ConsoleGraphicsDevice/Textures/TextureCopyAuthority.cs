// /*
//  * @file TextureCopyAuthority.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\TextureCopyAuthority.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Collections.Immutable;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static bool CheckWholeColorTransfer(
        nint value,
        nint queue,
        bool requireProducer)
    {
        if (queue == 0 || !IsResource(value: value))
        {
            return false;
        }

        var resource = (ResourceObject*)value;
        var description = resource->Description;

        if (!IsGpuCopyColorSurface(description: description))
        {
            return false;
        }

        // The ledger lock is reentrant. Keep one consistent subresource snapshot
        // while checking the selected whole allocation; never wait for the GPU here.
        lock (TextureSubresourceWriterGate)
        {
            var count = (uint)description.MipLevels * description.DepthOrArraySize;

            for (var subresource = 0U; subresource < count; subresource++)
            {
                if (!CheckDecorationContent(
                        resource: value,
                        subresource: subresource,
                        queue: queue,
                        requireProducer: requireProducer,
                        diagnostic: out var diagnostic)
                    || diagnostic)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsCpuOriginTextureCopyShape(
        in ResourceDescription source,
        in ResourceDescription destination)
    {
        // The upload plan describes the source's guest layout and the host's
        // logical texel layout. Require exact typed format and shape; do not
        // reinterpret compressed, depth, MSAA, or typeless data here.
        return (source.Flags & TextureGpuWriteFlags) == 0
            && Texture2DGeometry.TryGetExtent(
                description: source,
                subresource: 0,
                width: out var _,
                height: out var _)
            && IsGpuCopyColorSurface(description: destination)
            && source.Width == destination.Width
            && source.Height == destination.Height
            && source.MipLevels == destination.MipLevels
            && source.DepthOrArraySize == destination.DepthOrArraySize
            && source.Format == destination.Format
            && HostTextureViewFormats.BackingFormat(guest: source)
            == HostTextureViewFormats.BackingFormat(guest: destination)
            && HostTextureViewFormats.TryGetColorCopyFormat(
                storage: source.Format,
                format: out var _)
            && TryLinearPixelBytes(
                format: source.Format,
                bytes: out var _);
    }

    private static bool HasCpuOriginTextureAuthority(
        ResourceObject* source)
    {
        lock (TextureSubresourceWriterGate)
        {
            var key = ((nint)source, source->Generation);

            return Volatile.Read(location: ref source->HostWriterQueue) == 0
                && !ColorSubresourceWriters.ContainsKey(key: key)
                && !PendingRegionImages.ContainsKey(key: key)
                && !DecorationDiagnosticWriters.ContainsKey(key: key)
                && !CompletedDepthPlanes.ContainsKey(key: key)
                && !CompletedStencilPlanes.ContainsKey(key: key);
        }
    }

    private static bool TryRecordCpuOriginTextureCopy(
        nint self,
        ResourceObject* destination,
        ResourceObject* source)
    {
        if (!IsCpuOriginTextureCopyShape(
                source: source->Description,
                destination: destination->Description)
            || !HasCpuOriginTextureAuthority(source: source)
            || !TryPlanTextureTexture(
                description: source->Description,
                plan: out var plan)
            || plan == null
            || !TryProveTextureTransferBacking(
                source: source,
                destination: destination,
                proof: out var proof,
                reason: out var _,
                allowPrivateDestination: true)
            || proof?.DestinationKind == ReservedTransferBacking)
        {
            return false;
        }

        return TryRecordGpuTextureTransfer(
            self: self,
            destination: destination,
            source: source,
            backingProof: proof,
            cpuOrigin: true);
    }

    private static void ExecuteCpuOriginTextureCopy(
        nint queue,
        GpuTextureTransfer transfer)
    {
        var source = (ResourceObject*)transfer.Source;
        var destination = (ResourceObject*)transfer.Destination;

        if (!IsCpuOriginTextureCopyShape(
                source: source->Description,
                destination: destination->Description)
            || !HasCpuOriginTextureAuthority(source: source)
            || !CheckWholeColorTransfer(
                value: transfer.Destination,
                queue: queue,
                requireProducer: false)
            || !ResourceFootprint(
                description: destination->Description,
                info: out var footprint)
            || (transfer.BackingProof is null
                && (!HasOwnedTextureBacking(resource: source) || !HasOwnedTextureBacking(resource: destination))))
        {
            RefuseUnavailableProducer(
                family: "CpuOriginTextureCopy",
                reason: "source or destination authority not established");

            return;
        }

        CheckHostResult(
            resultCode: MaterializeHostResource(
                value: transfer.Destination,
                host: out var host),
            operation: "CPU-origin texture destination");

        RequireHostObject(
            value: host,
            name: "CPU-origin texture destination");

        ReserveGpuWritableBacking(
            resource: destination,
            bytes: footprint.Size,
            force: true);

        if (transfer.BackingProof is { } before
            && !IsTextureTransferBackingCurrent(
                source: source,
                destination: destination,
                proof: before))
        {
            Environment.FailFast(message: "[graphics] CPU-origin copy physical mapping changed before upload.");
        }

        // Stage from the explicit source into the destination directly. Do not
        // mark the CPU source as a GPU producer or populate arbitrary sampled targets.
        if (!UploadTextureTexture(
                queue: queue,
                guest: transfer.Source,
                host: host,
                failure: out var failure,
                expectedBacking: transfer.BackingProof?.SourceRuns
                ?? default(ImmutableArray<(ulong SectionId, ulong ByteOffset, ulong ByteLength)>),
                requireBackingIdentity: true))
        {
            RefuseUnavailableProducer(
                family: "CpuOriginTextureCopy",
                reason: failure);

            return;
        }

        CheckHostResult(
            resultCode: _host->GetDeviceRemovedReason(),
            operation: "CPU-origin texture upload device status");

        if (!HasCpuOriginTextureAuthority(source: source)
            || destination->HostResource != host
            || (transfer.BackingProof is { } after
                && !IsTextureTransferBackingCurrent(
                    source: source,
                    destination: destination,
                    proof: after)))
        {
            Environment.FailFast(message: "[graphics] CPU-origin copy authority changed before publication.");
        }

        MarkGpuWrite(
            resource: transfer.Destination,
            queue: queue);

        TraceGraphicsSuccess(
            message: $"[graphics] IRX-TEXTURE-CPU-COPY completed: source={transfer.SourceGeneration}; "
            + $"destination={transfer.DestinationGeneration}; mips={destination->Description.MipLevels}; "
            + $"slices={destination->Description.DepthOrArraySize}.");
    }
}
