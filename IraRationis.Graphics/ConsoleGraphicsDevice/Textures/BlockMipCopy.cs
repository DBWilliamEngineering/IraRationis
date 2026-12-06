// /*
//  * @file BlockMipCopy.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\BlockMipCopy.cs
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
    private static bool TryRecordBlockMipCopy(
        nint self,
        nint destination,
        uint x,
        uint y,
        uint z,
        nint source,
        nint box)
    {
        if (x != 0
            || y != 0
            || z != 0
            || !TryReadLinearCopyLocation(
                address: source,
                location: out var from)
            || !TryReadLinearCopyLocation(
                address: destination,
                location: out var to)
            || from.Kind != 0
            || to.Kind != 0
            || from.Resource == to.Resource
            || !IsResource(value: from.Resource)
            || !IsResource(value: to.Resource))
        {
            return false;
        }

        var input = (ResourceObject*)from.Resource;
        var output = (ResourceObject*)to.Resource;

        if (!BlockCopyPolicy.TryPlan(
                source: input->Description,
                sourceSubresource: from.SubresourceIndex,
                destination: output->Description,
                destinationSubresource: to.SubresourceIndex,
                plan: out var plan))
        {
            return false;
        }

        // A full explicit box and a null box have identical semantics here. A partial copy
        // cannot establish a complete subresource writer until we have region coverage tracking.
        if (box != 0
            && (!TryReadLinearCopyBox(
                    address: box,
                    box: out var region)
                || region.Left != 0
                || region.Top != 0
                || region.Front != 0
                || region.Back != 1
                || region.Right != plan.SourceWidth
                || region.Bottom != plan.SourceHeight))
        {
            return false;
        }

        if (!TryProveTextureTransferBacking(
                source: input,
                destination: output,
                proof: out var proof,
                reason: out var reason))
        {
            Console.Error.WriteLine(value: $"[graphics] IRX-BC-COPY backing refused: {reason}.");

            return false;
        }

        if (!TryRecordGpuTextureTransfer(
                self: self,
                destination: output,
                source: input,
                subresources: new GpuTextureSubresourceCopy(
                    Source: from.SubresourceIndex,
                    Destination: to.SubresourceIndex),
                backingProof: proof,
                blockCopy: plan))
        {
            return false;
        }

        TraceGraphicsSuccess(
            message: $"[graphics] IRX-BC-COPY RECORDED {plan.SourceFormat}:{plan.SourceWidth}x{plan.SourceHeight} "
            + $"-> {plan.DestinationFormat}:{plan.DestinationWidth}x{plan.DestinationHeight}; "
            + $"subresources={plan.SourceSubresource}->{plan.DestinationSubresource}; "
            + $"bridge={plan.RequiresBridge}; backing={reason}.");

        return true;
    }

    private static void TraceCopyTextureRefusal(
        nint destination,
        uint x,
        uint y,
        uint z,
        nint source,
        nint box,
        uint flags)
    {
        if (!ShouldReportGraphicsRefusal(
                counter: ref _textureCopyRefusals,
                count: out var count))
        {
            return;
        }

        Console.Error.WriteLine(
            value:
            $"[graphics] IRX-COPY REFUSED: flags=0x{flags:X}; dst={x},{y},{z}; box=0x{box:X}; observations={count}.");

        TraceCopyLocation(
            label: "source",
            address: source);

        TraceCopyLocation(
            label: "destination",
            address: destination);

        if (box != 0
            && TryReadLinearCopyBox(
                address: box,
                box: out var region))
        {
            Console.Error.WriteLine(
                value: $"[graphics] IRX-COPY source box={region.Left},{region.Top},{region.Front}"
                + $"..{region.Right},{region.Bottom},{region.Back}.");
        }
    }

    private static void TraceCopyLocation(
        string label,
        nint address)
    {
        if (!TryReadLinearCopyLocation(
                address: address,
                location: out var location)
            || !IsResource(value: location.Resource))
        {
            Console.Error.WriteLine(value: $"[graphics] IRX-COPY {label}: invalid copy location 0x{address:X}.");

            return;
        }

        var resource = (ResourceObject*)location.Resource;
        var description = resource->Description;

        // Copy locations use a discriminated union. Inactive words are unspecified.
        var detail = location.Kind == 0
            ? $"subresource={location.SubresourceIndex}"
            : $"footprint={location.Format}:{location.Width}x{location.Height}x{location.Depth}; "
            + $"pitch={location.Pitch}; offset=0x{location.Offset:X}";

        Console.Error.WriteLine(
            value: $"[graphics] IRX-COPY {label}: kind={location.Kind}; {detail}; "
            + $"resource=0x{location.Resource:X}; generation={resource->Generation}; "
            + $"address=0x{resource->Address:X}; extent={description.Width}x{description.Height}x{description.DepthOrArraySize}; "
            + $"format={description.Format}; mips={description.MipLevels}; layout=0x{description.Layout:X}; "
            + $"flags=0x{description.Flags:X}; host=0x{resource->HostResource:X}.");
    }

    private static D3D12_PLACED_SUBRESOURCE_FOOTPRINT GetBlockCopyFootprint(
        nint texture,
        uint subresource,
        uint expectedRows,
        uint expectedRowBytes,
        out ulong total)
    {
        var description = ((ID3D12Resource*)texture)->GetDesc();
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint = default;
        uint rows = 0;
        ulong rowBytes = 0;
        ulong required = 0;

        _host->GetCopyableFootprints(
            pResourceDesc: &description,
            FirstSubresource: subresource,
            NumSubresources: 1,
            BaseOffset: 0,
            pLayouts: &footprint,
            pNumRows: &rows,
            pRowSizeInBytes: &rowBytes,
            pTotalBytes: &required);

        if (rows != expectedRows
            || rowBytes != expectedRowBytes
            || footprint.Offset != 0
            || footprint.Footprint.Depth != 1
            || footprint.Footprint.RowPitch < expectedRowBytes
            || footprint.Footprint.RowPitch % 256 != 0
            || required == 0
            || required > 64UL << 20
            || (ulong)(rows - 1) * footprint.Footprint.RowPitch + rowBytes > required)
        {
            throw new InvalidOperationException(
                message: "IRX block copy native footprint does not match the storage contract.");
        }

        total = required;

        return footprint;
    }

    private static void ExecuteBlockMipCopy(
        nint queue,
        nint source,
        nint destination,
        in BlockCopyPlan plan)
    {
        // No CPU mapping or readback in the live path. Both native locations are created from
        // the device's own footprint query, never from guessed guest tiling.
        using var utility = AcquireUtilityContext(
            uploadBytes: 0,
            descriptorCount: 0);

        var list = utility.List;
        var commands = (ID3D12GraphicsCommandList*)list;
        nint scratch = 0;

        try
        {
            D3D12_PLACED_SUBRESOURCE_FOOTPRINT from = default;
            D3D12_PLACED_SUBRESOURCE_FOOTPRINT to = default;

            if (plan.RequiresBridge)
            {
                from = GetBlockCopyFootprint(
                    texture: source,
                    subresource: plan.SourceSubresource,
                    expectedRows: plan.Rows,
                    expectedRowBytes: plan.RowBytes,
                    total: out var sourceBytes);

                to = GetBlockCopyFootprint(
                    texture: destination,
                    subresource: plan.DestinationSubresource,
                    expectedRows: plan.Rows,
                    expectedRowBytes: plan.RowBytes,
                    total: out var destinationBytes);

                if (from.Footprint.RowPitch != to.Footprint.RowPitch)
                {
                    throw new InvalidOperationException(
                        message: "IRX block copy row pitches differ; repacking is not implemented.");
                }

                CheckHostResult(
                    resultCode: CreateHostResource(
                        description: HostBufferDescription(
                            bytes: Math.Max(
                                val1: sourceBytes,
                                val2: destinationBytes)),
                        heapKind: 1,
                        state: CopyDestination,
                        output: &scratch),
                    operation: "IRX block copy GPU scratch");

                RequireHostObject(
                    value: scratch,
                    name: "IRX block copy GPU scratch");
            }

            TransitionHostResource(
                list: list,
                resource: source,
                before: 0,
                after: CopySource,
                subresource: plan.SourceSubresource);

            TransitionHostResource(
                list: list,
                resource: destination,
                before: 0,
                after: CopyDestination,
                subresource: plan.DestinationSubresource);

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

                commands->CopyTextureRegion(
                    pDst: &sourceBuffer,
                    DstX: 0,
                    DstY: 0,
                    DstZ: 0,
                    pSrc: &sourceLocation,
                    pSrcBox: null);

                TransitionHostResource(
                    list: list,
                    resource: scratch,
                    before: CopyDestination,
                    after: CopySource);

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

                commands->CopyTextureRegion(
                    pDst: &destinationLocation,
                    DstX: 0,
                    DstY: 0,
                    DstZ: 0,
                    pSrc: &destinationBuffer,
                    pSrcBox: null);
            }
            else
            {
                RecordGpuTextureSubresourceCopy(
                    list: commands,
                    destination: destination,
                    source: source,
                    subresources: new GpuTextureSubresourceCopy(
                        Source: plan.SourceSubresource,
                        Destination: plan.DestinationSubresource));
            }

            TransitionHostResource(
                list: list,
                resource: destination,
                before: CopyDestination,
                after: 0,
                subresource: plan.DestinationSubresource);

            TransitionHostResource(
                list: list,
                resource: source,
                before: CopySource,
                after: 0,
                subresource: plan.SourceSubresource);

            utility.SubmitAndWait(queue: queue);

            CheckHostResult(
                resultCode: _host->GetDeviceRemovedReason(),
                operation: "IRX block copy device status");
        }
        finally
        {
            ReleaseHostObject(value: scratch);
        }
    }
}
