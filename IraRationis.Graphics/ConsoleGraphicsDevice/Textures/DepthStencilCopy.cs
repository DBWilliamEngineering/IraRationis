// SPDX-License-Identifier: GPL-3.0-or-later
// Explicit ordered depth/stencil transfers; never synthesize an uninitialized plane.

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static bool CanCopyDepthStencil(in ResourceDescription source, in ResourceDescription destination)
    {
        return IsDecorationDepthStencilPlane(source, 0) && IsDecorationDepthStencilPlane(destination, 0) &&
               source.Width is > 0 and <= 16384 && source.Height is > 0 and <= 16384 &&
               source.Width == destination.Width && source.Height == destination.Height &&
               source.SampleQuality == 0 && destination.SampleQuality == 0 &&
               source.Layout == 0 && destination.Layout == 0 &&
               (source.Flags & 7U) == 2 && (destination.Flags & 7U) == 2 &&
               HostTextureViewFormats.BackingFormat(source) == HostTextureViewFormats.BackingFormat(destination);
    }

    private static bool TryRecordDepthStencilPlaneCopy(nint self, nint destination, uint x, uint y, uint z,
        nint source, nint box)
    {
        const uint subresource = (uint)D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;

        // D3D12 depth/stencil copies must cover an entire subresource with a null box.
        if (x != 0 || y != 0 || z != 0 || box != 0 ||
            !TryReadLinearCopyLocation(destination, out var to) || to.Kind != subresource ||
            !TryReadLinearCopyLocation(source, out var from) || from.Kind != subresource ||
            !IsResource(to.Resource) || !IsResource(from.Resource) || from.Resource == to.Resource ||
            from.SubresourceIndex > 1 || from.SubresourceIndex != to.SubresourceIndex)
        {
            return false;
        }

        return TryRecordDepthStencilTransfer(self, (ResourceObject*)to.Resource, (ResourceObject*)from.Resource,
            new GpuTextureSubresourceCopy(from.SubresourceIndex, to.SubresourceIndex));
    }

    private static bool TryRecordDepthStencilTransfer(nint self, ResourceObject* destination, ResourceObject* source,
        GpuTextureSubresourceCopy? planes)
    {
        if (source == destination || !CanCopyDepthStencil(source->Description, destination->Description) ||
            (planes is { } selection && (selection.Source > 1 || selection.Source != selection.Destination)) ||
            !TryProveTextureTransferBacking(source, destination, out var proof, out _, true) ||
            proof?.DestinationKind == ReservedTransferBacking)
        {
            return false;
        }

        return TryRecordGpuTextureTransfer(self, destination, source, subresources: planes, backingProof: proof,
            depthStencil: true);
    }

    private static bool HasDepthStencilCopyAuthority(nint resource, nint queue, uint planes, bool requireProducer)
    {
        lock (TextureSubresourceWriterGate)
        {
            for (var plane = 0U; plane < 2; plane++)
            {
                // Require the selected source planes to be initialized. Also reject a foreign
                // or diagnostic writer on the other plane of this combined allocation.
                var required = requireProducer && (planes & (1U << (int)plane)) != 0;

                if (!CheckDecorationContent(resource, plane, queue, required, out var diagnostic) || diagnostic)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static void ExecuteDepthStencilCopy(nint queue, GpuTextureTransfer transfer)
    {
        var from = (ResourceObject*)transfer.Source;
        var to = (ResourceObject*)transfer.Destination;
        var selected = transfer.Subresources;
        var plane = selected?.Source ?? uint.MaxValue;

        if (!CanCopyDepthStencil(from->Description, to->Description) ||
            (selected.HasValue && (plane > 1 || plane != selected.Value.Destination)) ||
            transfer.CpuOrigin || transfer.ResolveFormat != 0 || transfer.BlockCopy.HasValue ||
            transfer.BlockRegion.HasValue || transfer.DecorationInput != null || transfer.DecorationOutput != null ||
            (transfer.BackingProof is null && (!HasOwnedTextureBacking(from) || !HasOwnedTextureBacking(to))))
        {
            Environment.FailFast("[graphics] Depth/stencil transfer contract changed before execution.");
        }

        var planes = selected.HasValue ? 1U << (int)plane : 3U;

        if (from->HostResource == 0 || !HasDepthStencilCopyAuthority(transfer.Source, queue, planes, true) ||
            !HasDepthStencilCopyAuthority(transfer.Destination, queue, planes, false))
        {
            RefuseUnavailableProducer("DepthStencilCopy", "authoritative same-queue depth/stencil planes unavailable");

            return;
        }

        CheckHostResult(MaterializeHostResource(transfer.Destination, out var destination), "depth copy destination");
        var source = from->HostResource;

        if (!ResourceFootprint(to->Description, out var footprint) || destination == 0 || source == destination)
        {
            Environment.FailFast("[graphics] Depth/stencil copy host allocation or extent invalid.");
        }

        ReserveGpuWritableBacking(to, footprint.Size, true);

        if (transfer.BackingProof is { } before && !IsTextureTransferBackingCurrent(from, to, before))
        {
            Environment.FailFast("[graphics] Depth/stencil copy backing changed during preparation.");
        }

        using var utility = AcquireUtilityContext(0, 0);
        TransitionHostResource(utility.List, source, 0, CopySource, plane);
        TransitionHostResource(utility.List, destination, 0, CopyDestination, plane);
        var native = (ID3D12GraphicsCommandList*)utility.List;

        if (selected is { } copy)
        {
            RecordGpuTextureSubresourceCopy(native, destination, source, copy);
        }
        else
        {
            native->CopyResource((ID3D12Resource*)destination, (ID3D12Resource*)source);
        }

        TransitionHostResource(utility.List, destination, CopyDestination, 0, plane);
        TransitionHostResource(utility.List, source, CopySource, 0, plane);
        utility.SubmitAndWait(queue);
        CheckHostResult(_host->GetDeviceRemovedReason(), "depth copy device status");

        if (from->HostResource != source || to->HostResource != destination ||
            (transfer.BackingProof is { } after && !IsTextureTransferBackingCurrent(from, to, after)))
        {
            Environment.FailFast("[graphics] Depth/stencil copy authority changed before publication.");
        }

        PublishDepthStencilPlanes(transfer.Destination, queue, planes, true);
        TraceGraphicsSuccess($"[graphics] IRX-DEPTH-COPY completed; planes=0x{planes:X}; " +
                             $"source={transfer.SourceGeneration}; destination={transfer.DestinationGeneration}.");
    }
}
