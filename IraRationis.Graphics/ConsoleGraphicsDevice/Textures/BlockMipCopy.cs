// SPDX-License-Identifier: GPL-3.0-or-later

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static bool TryRecordBlockMipCopy(nint self, nint destination, uint x, uint y, uint z,
        nint source, nint box)
    {
        if (x != 0 || y != 0 || z != 0 || !TryReadLinearCopyLocation(source, out var from) ||
            !TryReadLinearCopyLocation(destination, out var to) || from.Kind != 0 || to.Kind != 0 ||
            from.Resource == to.Resource || !IsResource(from.Resource) || !IsResource(to.Resource))
        {
            return false;
        }

        var input = (ResourceObject*)from.Resource;
        var output = (ResourceObject*)to.Resource;

        if (!BlockCopyPolicy.TryPlan(input->Description, from.SubresourceIndex, output->Description,
                to.SubresourceIndex, out var plan))
        {
            return false;
        }

        // A full explicit box and a null box have identical semantics here. A partial copy
        // cannot establish a complete subresource writer until we have region coverage tracking.
        if (box != 0 && (!TryReadLinearCopyBox(box, out var region) || region.Left != 0 || region.Top != 0 ||
                         region.Front != 0 || region.Back != 1 || region.Right != plan.SourceWidth ||
                         region.Bottom != plan.SourceHeight))
        {
            return false;
        }

        if (!TryProveTextureTransferBacking(input, output, out var proof, out var reason))
        {
            Console.Error.WriteLine($"[graphics] IRX-BC-COPY backing refused: {reason}.");

            return false;
        }

        if (!TryRecordGpuTextureTransfer(self, output, input,
                subresources: new GpuTextureSubresourceCopy(from.SubresourceIndex, to.SubresourceIndex),
                backingProof: proof, blockCopy: plan))
        {
            return false;
        }

        TraceGraphicsSuccess(
            $"[graphics] IRX-BC-COPY RECORDED {plan.SourceFormat}:{plan.SourceWidth}x{plan.SourceHeight} " +
            $"-> {plan.DestinationFormat}:{plan.DestinationWidth}x{plan.DestinationHeight}; " +
            $"subresources={plan.SourceSubresource}->{plan.DestinationSubresource}; " +
            $"bridge={plan.RequiresBridge}; backing={reason}.");

        return true;
    }

    private static void TraceCopyTextureRefusal(nint destination, uint x, uint y, uint z, nint source,
        nint box, uint flags)
    {
        if (!ShouldReportGraphicsRefusal(ref _textureCopyRefusals, out var count))
        {
            return;
        }

        Console.Error.WriteLine($"[graphics] IRX-COPY REFUSED: flags=0x{flags:X}; dst={x},{y},{z}; box=0x{box:X}; observations={count}.");
        TraceCopyLocation("source", source);
        TraceCopyLocation("destination", destination);

        if (box != 0 && TryReadLinearCopyBox(box, out var region))
        {
            Console.Error.WriteLine($"[graphics] IRX-COPY source box={region.Left},{region.Top},{region.Front}" +
                                    $"..{region.Right},{region.Bottom},{region.Back}.");
        }
    }

    private static void TraceCopyLocation(string label, nint address)
    {
        if (!TryReadLinearCopyLocation(address, out var location) || !IsResource(location.Resource))
        {
            Console.Error.WriteLine($"[graphics] IRX-COPY {label}: invalid copy location 0x{address:X}.");

            return;
        }

        var resource = (ResourceObject*)location.Resource;
        var description = resource->Description;
        // Copy locations use a discriminated union. Inactive words are unspecified.
        var detail = location.Kind == 0
            ? $"subresource={location.SubresourceIndex}"
            : $"footprint={location.Format}:{location.Width}x{location.Height}x{location.Depth}; " +
              $"pitch={location.Pitch}; offset=0x{location.Offset:X}";
        Console.Error.WriteLine(
            $"[graphics] IRX-COPY {label}: kind={location.Kind}; {detail}; " +
            $"resource=0x{location.Resource:X}; generation={resource->Generation}; " +
            $"address=0x{resource->Address:X}; extent={description.Width}x{description.Height}x{description.DepthOrArraySize}; "
            +
            $"format={description.Format}; mips={description.MipLevels}; layout=0x{description.Layout:X}; " +
            $"flags=0x{description.Flags:X}; host=0x{resource->HostResource:X}.");
    }

    private static D3D12_PLACED_SUBRESOURCE_FOOTPRINT GetBlockCopyFootprint(nint texture, uint subresource,
        uint expectedRows, uint expectedRowBytes, out ulong total)
    {
        var description = ((ID3D12Resource*)texture)->GetDesc();
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint = default;
        uint rows = 0;
        ulong rowBytes = 0;
        ulong required = 0;
        _host->GetCopyableFootprints(&description, subresource, 1, 0, &footprint, &rows, &rowBytes, &required);

        if (rows != expectedRows || rowBytes != expectedRowBytes || footprint.Offset != 0 ||
            footprint.Footprint.Depth != 1 || footprint.Footprint.RowPitch < expectedRowBytes ||
            footprint.Footprint.RowPitch % 256 != 0 || required == 0 || required > 64UL << 20 ||
            (ulong)(rows - 1) * footprint.Footprint.RowPitch + rowBytes > required)
        {
            throw new InvalidOperationException("IRX block copy native footprint does not match the storage contract.");
        }

        total = required;

        return footprint;
    }

    private static void ExecuteBlockMipCopy(nint queue, nint source, nint destination, in BlockCopyPlan plan)
    {
        // No CPU mapping or readback in the live path. Both native locations are created from
        // the device's own footprint query, never from guessed guest tiling.
        using var utility = AcquireUtilityContext(0, 0);
        var list = utility.List;
        var commands = (ID3D12GraphicsCommandList*)list;
        nint scratch = 0;

        try
        {
            D3D12_PLACED_SUBRESOURCE_FOOTPRINT from = default;
            D3D12_PLACED_SUBRESOURCE_FOOTPRINT to = default;

            if (plan.RequiresBridge)
            {
                from = GetBlockCopyFootprint(source, plan.SourceSubresource, plan.Rows, plan.RowBytes,
                    out var sourceBytes);
                to = GetBlockCopyFootprint(destination, plan.DestinationSubresource, plan.Rows, plan.RowBytes,
                    out var destinationBytes);

                if (from.Footprint.RowPitch != to.Footprint.RowPitch)
                {
                    throw new InvalidOperationException(
                        "IRX block copy row pitches differ; repacking is not implemented.");
                }

                CheckHostResult(CreateHostResource(HostBufferDescription(Math.Max(sourceBytes, destinationBytes)),
                    1, CopyDestination, &scratch), "IRX block copy GPU scratch");
                RequireHostObject(scratch, "IRX block copy GPU scratch");
            }

            TransitionHostResource(list, source, 0, CopySource, plan.SourceSubresource);
            TransitionHostResource(list, destination, 0, CopyDestination, plan.DestinationSubresource);

            if (plan.RequiresBridge)
            {
                var sourceLocation = new D3D12_TEXTURE_COPY_LOCATION
                {
                    pResource = (ID3D12Resource*)source,
                    Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX,
                    SubresourceIndex = plan.SourceSubresource
                };
                var sourceBuffer = new D3D12_TEXTURE_COPY_LOCATION
                {
                    pResource = (ID3D12Resource*)scratch,
                    Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT,
                    PlacedFootprint = from
                };
                commands->CopyTextureRegion(&sourceBuffer, 0, 0, 0, &sourceLocation, null);
                TransitionHostResource(list, scratch, CopyDestination, CopySource);
                var destinationBuffer = new D3D12_TEXTURE_COPY_LOCATION
                {
                    pResource = (ID3D12Resource*)scratch,
                    Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT,
                    PlacedFootprint = to
                };
                var destinationLocation = new D3D12_TEXTURE_COPY_LOCATION
                {
                    pResource = (ID3D12Resource*)destination,
                    Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX,
                    SubresourceIndex = plan.DestinationSubresource
                };
                commands->CopyTextureRegion(&destinationLocation, 0, 0, 0, &destinationBuffer, null);
            }
            else
            {
                RecordGpuTextureSubresourceCopy(commands, destination, source,
                    new GpuTextureSubresourceCopy(plan.SourceSubresource, plan.DestinationSubresource));
            }

            TransitionHostResource(list, destination, CopyDestination, 0, plan.DestinationSubresource);
            TransitionHostResource(list, source, CopySource, 0, plan.SourceSubresource);
            utility.SubmitAndWait(queue);
            CheckHostResult(_host->GetDeviceRemovedReason(), "IRX block copy device status");
        }
        finally
        {
            ReleaseHostObject(scratch);
        }
    }
}
