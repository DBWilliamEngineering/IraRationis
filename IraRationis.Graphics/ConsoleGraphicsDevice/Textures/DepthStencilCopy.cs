// /*
//  * @file DepthStencilCopy.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\DepthStencilCopy.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static bool CanCopyDepthStencil(
        in ResourceDescription source,
        in ResourceDescription destination)
    {
        return IsDecorationDepthStencilPlane(
                description: source,
                subresource: 0)
            && IsDecorationDepthStencilPlane(
                description: destination,
                subresource: 0)
            && source.Width is > 0 and <= 16384
            && source.Height is > 0 and <= 16384
            && source.Width == destination.Width
            && source.Height == destination.Height
            && source.SampleQuality == 0
            && destination.SampleQuality == 0
            && source.Layout == 0
            && destination.Layout == 0
            && (source.Flags & 7U) == 2
            && (destination.Flags & 7U) == 2
            && HostTextureViewFormats.BackingFormat(guest: source)
            == HostTextureViewFormats.BackingFormat(guest: destination);
    }

    private static bool TryRecordDepthStencilPlaneCopy(
        nint self,
        nint destination,
        uint x,
        uint y,
        uint z,
        nint source,
        nint box)
    {
        const uint subresource = (uint)D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;

        // D3D12 depth/stencil copies must cover an entire subresource with a null box.
        if (x != 0
            || y != 0
            || z != 0
            || box != 0
            || !TryReadLinearCopyLocation(
                address: destination,
                location: out var to)
            || to.Kind != subresource
            || !TryReadLinearCopyLocation(
                address: source,
                location: out var from)
            || from.Kind != subresource
            || !IsResource(value: to.Resource)
            || !IsResource(value: from.Resource)
            || from.Resource == to.Resource
            || from.SubresourceIndex > 1
            || from.SubresourceIndex != to.SubresourceIndex)
        {
            return false;
        }

        return TryRecordDepthStencilTransfer(
            self: self,
            destination: (ResourceObject*)to.Resource,
            source: (ResourceObject*)from.Resource,
            planes: new GpuTextureSubresourceCopy(
                Source: from.SubresourceIndex,
                Destination: to.SubresourceIndex));
    }

    private static bool TryRecordDepthStencilTransfer(
        nint self,
        ResourceObject* destination,
        ResourceObject* source,
        GpuTextureSubresourceCopy? planes)
    {
        if (source == destination
            || !CanCopyDepthStencil(
                source: source->Description,
                destination: destination->Description)
            || (planes is { } selection && (selection.Source > 1 || selection.Source != selection.Destination))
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
            subresources: planes,
            backingProof: proof,
            depthStencil: true);
    }

    private static bool HasDepthStencilCopyAuthority(
        nint resource,
        nint queue,
        uint planes,
        bool requireProducer)
    {
        lock (TextureSubresourceWriterGate)
        {
            for (var plane = 0U; plane < 2; plane++)
            {
                // Require the selected source planes to be initialized. Also reject a foreign
                // or diagnostic writer on the other plane of this combined allocation.
                var required = requireProducer && (planes & (1U << (int)plane)) != 0;

                if (!CheckDecorationContent(
                        resource: resource,
                        subresource: plane,
                        queue: queue,
                        requireProducer: required,
                        diagnostic: out var diagnostic)
                    || diagnostic)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static void ExecuteDepthStencilCopy(
        nint queue,
        GpuTextureTransfer transfer)
    {
        var from = (ResourceObject*)transfer.Source;
        var to = (ResourceObject*)transfer.Destination;
        var selected = transfer.Subresources;
        var plane = selected?.Source ?? uint.MaxValue;

        if (!CanCopyDepthStencil(
                source: from->Description,
                destination: to->Description)
            || (selected.HasValue && (plane > 1 || plane != selected.Value.Destination))
            || transfer.CpuOrigin
            || transfer.ResolveFormat != 0
            || transfer.BlockCopy.HasValue
            || transfer.BlockRegion.HasValue
            || transfer.DecorationInput != null
            || transfer.DecorationOutput != null
            || (transfer.BackingProof is null
                && (!HasOwnedTextureBacking(resource: from) || !HasOwnedTextureBacking(resource: to))))
        {
            Environment.FailFast(message: "[graphics] Depth/stencil transfer contract changed before execution.");
        }

        var planes = selected.HasValue
            ? 1U << (int)plane
            : 3U;

        if (from->HostResource == 0
            || !HasDepthStencilCopyAuthority(
                resource: transfer.Source,
                queue: queue,
                planes: planes,
                requireProducer: true)
            || !HasDepthStencilCopyAuthority(
                resource: transfer.Destination,
                queue: queue,
                planes: planes,
                requireProducer: false))
        {
            RefuseUnavailableProducer(
                family: "DepthStencilCopy",
                reason: "authoritative same-queue depth/stencil planes unavailable");

            return;
        }

        CheckHostResult(
            resultCode: MaterializeHostResource(
                value: transfer.Destination,
                host: out var destination),
            operation: "depth copy destination");

        var source = from->HostResource;

        if (!ResourceFootprint(
                description: to->Description,
                info: out var footprint)
            || destination == 0
            || source == destination)
        {
            Environment.FailFast(message: "[graphics] Depth/stencil copy host allocation or extent invalid.");
        }

        ReserveGpuWritableBacking(
            resource: to,
            bytes: footprint.Size,
            force: true);

        if (transfer.BackingProof is { } before
            && !IsTextureTransferBackingCurrent(
                source: from,
                destination: to,
                proof: before))
        {
            Environment.FailFast(message: "[graphics] Depth/stencil copy backing changed during preparation.");
        }

        using var utility = AcquireUtilityContext(
            uploadBytes: 0,
            descriptorCount: 0);

        TransitionHostResource(
            list: utility.List,
            resource: source,
            before: 0,
            after: CopySource,
            subresource: plane);

        TransitionHostResource(
            list: utility.List,
            resource: destination,
            before: 0,
            after: CopyDestination,
            subresource: plane);

        var native = (ID3D12GraphicsCommandList*)utility.List;

        if (selected is { } copy)
        {
            RecordGpuTextureSubresourceCopy(
                list: native,
                destination: destination,
                source: source,
                subresources: copy);
        }
        else
        {
            native->CopyResource(
                pDstResource: (ID3D12Resource*)destination,
                pSrcResource: (ID3D12Resource*)source);
        }

        TransitionHostResource(
            list: utility.List,
            resource: destination,
            before: CopyDestination,
            after: 0,
            subresource: plane);

        TransitionHostResource(
            list: utility.List,
            resource: source,
            before: CopySource,
            after: 0,
            subresource: plane);

        utility.SubmitAndWait(queue: queue);

        CheckHostResult(
            resultCode: _host->GetDeviceRemovedReason(),
            operation: "depth copy device status");

        if (from->HostResource != source
            || to->HostResource != destination
            || (transfer.BackingProof is { } after
                && !IsTextureTransferBackingCurrent(
                    source: from,
                    destination: to,
                    proof: after)))
        {
            Environment.FailFast(message: "[graphics] Depth/stencil copy authority changed before publication.");
        }

        PublishDepthStencilPlanes(
            target: transfer.Destination,
            queue: queue,
            planes: planes,
            completeCoverage: true);

        TraceGraphicsSuccess(
            message: $"[graphics] IRX-DEPTH-COPY completed; planes=0x{planes:X}; "
            + $"source={transfer.SourceGeneration}; destination={transfer.DestinationGeneration}.");
    }
}
