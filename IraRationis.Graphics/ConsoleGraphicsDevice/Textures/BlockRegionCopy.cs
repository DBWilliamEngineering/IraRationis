// /*
//  * @file BlockRegionCopy.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\BlockRegionCopy.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Compute;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static long _blockRegionAdmissionFailures;

    private static bool TryRecordBlockRegionCopy(
        nint self,
        nint destination,
        uint x,
        uint y,
        uint z,
        nint source,
        nint box)
    {
        if (z != 0
            || box == 0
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
            || !IsResource(value: to.Resource)
            || !TryReadLinearCopyBox(
                address: box,
                box: out var region))
        {
            return false;
        }

        var input = (ResourceObject*)from.Resource;
        var output = (ResourceObject*)to.Resource;

        if (!BlockRegionCopyPolicy.TryPlan(
                source: input->Description,
                sourceSubresource: from.SubresourceIndex,
                destination: output->Description,
                destinationSubresource: to.SubresourceIndex,
                x: x,
                y: y,
                box: region,
                plan: out var plan))
        {
            return false;
        }

        if (!TryProveTextureTransferBacking(
                source: input,
                destination: output,
                proof: out var proof,
                reason: out var reason,
                allowPrivateDestination: true)
            || proof?.DestinationKind == ReservedTransferBacking)
        {
            ReportBlockRegionAdmissionFailure(reason: $"backing: {reason}");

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
                blockRegion: plan))
        {
            ReportBlockRegionAdmissionFailure(reason: $"ordered transfer: listType={*(uint*)(self + 0x10)}");

            return false;
        }

        return true;
    }

    private static void ReportBlockRegionAdmissionFailure(
        string reason)
    {
        var count = Interlocked.Increment(location: ref _blockRegionAdmissionFailures);

        if (count <= 4 || (count & (count - 1)) == 0)
        {
            Console.Error.WriteLine(value: $"[graphics] IRX-BC-REGION admission #{count}: {reason}.");
        }
    }

    private static bool IsCurrentBlockRegionBacking(
        ResourceObject* source,
        ResourceObject* destination,
        TextureTransferBackingProof? proof)
    {
        if (proof is not null)
        {
            return IsTextureTransferBackingCurrent(
                source: source,
                destination: destination,
                proof: proof);
        }

        return HasOwnedTextureBacking(resource: source)
            && HasOwnedTextureBacking(resource: destination)
            && ResourceFootprint(
                description: source->Description,
                info: out var sourceFootprint)
            && ResourceFootprint(
                description: destination->Description,
                info: out var destinationFootprint)
            && MaximumDepthDisjointVirtualRanges(
                a: source->Address,
                aBytes: sourceFootprint.Size,
                b: destination->Address,
                bBytes: destinationFootprint.Size);
    }

    private static void ExecuteBlockRegionTransfer(
        nint queue,
        GpuTextureTransfer transfer,
        BlockRegionCopyPlan plan)
    {
        // The common transfer router already checked retained generations and backing proof.
        var source = (ResourceObject*)transfer.Source;
        var destination = (ResourceObject*)transfer.Destination;

        var box = new LinearCopyBox
        {
            Left = plan.SourceX, Top = plan.SourceY, Right = plan.SourceX + plan.Columns,
            Bottom = plan.SourceY + plan.Rows, Back = 1
        };

        if (!BlockRegionCopyPolicy.TryPlan(
                source: source->Description,
                sourceSubresource: plan.SourceSubresource,
                destination: destination->Description,
                destinationSubresource: 0,
                x: plan.DestinationX,
                y: plan.DestinationY,
                box: box,
                plan: out var current)
            || current != plan
            || !IsCurrentBlockRegionBacking(
                source: source,
                destination: destination,
                proof: transfer.BackingProof))
        {
            Environment.FailFast(message: "[graphics] IRX block region layout or backing changed before execution.");
        }

        if (!TryReadDecorationProducer(
                resource: transfer.Source,
                subresource: plan.SourceSubresource,
                queue: queue,
                diagnostic: out var sourceDiagnostic)
            || source->HostResource == 0)
        {
            if (TryOmitUnavailableProducer(
                    family: "BlockRegionCopy",
                    reason: "packed source producer not ready"))
            {
                return;
            }

            Environment.FailFast(message: "[graphics] IRX block region packed source producer not ready.");
        }

        var sourceHost = source->HostResource;

        CheckHostResult(
            resultCode: MaterializeHostResource(
                value: transfer.Destination,
                host: out var destinationHost),
            operation: "IRX block region destination");

        RequireHostObject(
            value: destinationHost,
            name: "IRX block region destination");

        if (sourceHost == destinationHost
            || !ResourceFootprint(
                description: destination->Description,
                info: out var footprint))
        {
            Environment.FailFast(message: "[graphics] IRX block region alias or destination footprint invalid.");

            return;
        }

        ReserveGpuWritableBacking(
            resource: destination,
            bytes: footprint.Size,
            force: true);

        if (!IsCurrentBlockRegionBacking(
                source: source,
                destination: destination,
                proof: transfer.BackingProof))
        {
            Environment.FailFast(message: "[graphics] IRX block region backing changed during materialization.");
        }

        var key = (transfer.Destination, transfer.DestinationGeneration);
        PendingRegionImage? pending;
        var diagnostic = sourceDiagnostic;

        lock (TextureSubresourceWriterGate)
        {
            if (PendingRegionImages.TryGetValue(
                    key: key,
                    value: out pending))
            {
                if (pending.Host != destinationHost
                    || pending.Queue != queue
                    || !MatchesRegionDestinationProof(
                        previous: pending.Backing,
                        current: transfer.BackingProof))
                {
                    if (TryOmitUnavailableProducer(
                            family: "BlockRegionCopy",
                            reason: "pending atlas belongs to another backing or queue"))
                    {
                        return;
                    }

                    Environment.FailFast(message: "[graphics] IRX block region pending atlas authority changed.");
                }
            }
            else
            {
                if (!CheckDecorationDestination(
                        resource: transfer.Destination,
                        subresource: 0,
                        queue: queue,
                        diagnostic: out var destinationDiagnostic))
                {
                    if (TryOmitUnavailableProducer(
                            family: "BlockRegionCopy",
                            reason: "destination authority unavailable"))
                    {
                        return;
                    }

                    Environment.FailFast(message: "[graphics] IRX block region destination authority unavailable.");
                }

                diagnostic |= destinationDiagnostic;

                // Existing complete content permits an ordered partial overwrite. Otherwise
                // track exact coverage in compressed blocks, not texels, until complete.
                if (!TryReadDecorationProducer(
                        resource: transfer.Destination,
                        subresource: 0,
                        queue: queue,
                        diagnostic: out var _))
                {
                    if (PendingRegionImages.Count >= MaximumPendingRegionImages)
                    {
                        if (TryOmitUnavailableProducer(
                                family: "BlockRegionCopy",
                                reason: "pending image budget exhausted"))
                        {
                            return;
                        }

                        Environment.FailFast(message: "[graphics] IRX block region pending image budget exhausted.");
                    }

                    pending = new PendingRegionImage(
                        host: destinationHost,
                        queue: queue,
                        width: plan.DestinationWidth / 4,
                        height: plan.DestinationHeight / 4,
                        backing: transfer.BackingProof);

                    PendingRegionImages.Add(
                        key: key,
                        value: pending);
                }
            }
        }

        ExecutePackedBlockRegion(
            queue: queue,
            source: sourceHost,
            destination: destinationHost,
            plan: plan);

        if (!IsResource(value: transfer.Source)
            || !IsResource(value: transfer.Destination)
            || source->Generation != transfer.SourceGeneration
            || destination->Generation != transfer.DestinationGeneration
            || source->HostResource != sourceHost
            || destination->HostResource != destinationHost
            || !IsCurrentBlockRegionBacking(
                source: source,
                destination: destination,
                proof: transfer.BackingProof))
        {
            Environment.FailFast(message: "[graphics] IRX block region authority changed after GPU submission.");
        }

        lock (TextureSubresourceWriterGate)
        {
            if (pending != null)
            {
                if (!PendingRegionImages.TryGetValue(
                        key: key,
                        value: out var live)
                    || !ReferenceEquals(
                        objA: live,
                        objB: pending))
                {
                    Environment.FailFast(message: "[graphics] IRX block region coverage ownership changed.");
                }

                pending.Diagnostic |= diagnostic;
                diagnostic = pending.Diagnostic;

                if (!pending.Add(
                        region: new RegionSampleCompiler.Region(
                            X: plan.DestinationX / 4,
                            Y: plan.DestinationY / 4,
                            Width: plan.Columns,
                            Height: plan.Rows)))
                {
                    return;
                }

                _ = PendingRegionImages.Remove(key: key);
            }

            if (diagnostic)
            {
                MarkDecorationDiagnosticWrite(
                    queue: queue,
                    resource: transfer.Destination,
                    subresource: 0);
            }
            else
            {
                PublishCompleteColorMip(
                    queue: queue,
                    resource: transfer.Destination,
                    mip: 0);
            }
        }

        TraceGraphicsSuccess(
            message: $"[graphics] IRX-BC-REGION full atlas authority published; diagnostic={diagnostic}.");
    }

    private static D3D12_PLACED_SUBRESOURCE_FOOTPRINT GetBlockRegionFootprint(
        nint texture,
        uint width,
        uint height,
        uint rows,
        uint rowBytes,
        out ulong total)
    {
        var description = ((ID3D12Resource*)texture)->GetDesc();
        description.Width = width;
        description.Height = height;
        description.DepthOrArraySize = 1;
        description.MipLevels = 1;
        description.Alignment = 0;
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint = default;
        uint actualRows = 0;
        ulong actualRowBytes = 0, required = 0;

        _host->GetCopyableFootprints(
            pResourceDesc: &description,
            FirstSubresource: 0,
            NumSubresources: 1,
            BaseOffset: 0,
            pLayouts: &footprint,
            pNumRows: &actualRows,
            pRowSizeInBytes: &actualRowBytes,
            pTotalBytes: &required);

        if (actualRows != rows
            || actualRowBytes != rowBytes
            || footprint.Offset != 0
            || footprint.Footprint.Width != width
            || footprint.Footprint.Height != height
            || footprint.Footprint.Depth != 1
            || footprint.Footprint.RowPitch < rowBytes
            || footprint.Footprint.RowPitch % 256 != 0
            || required == 0
            || required > 64UL << 20
            || (ulong)(rows - 1) * footprint.Footprint.RowPitch + rowBytes > required)
        {
            throw new InvalidOperationException(message: "IRX block region native footprint contract failed.");
        }

        total = required;

        return footprint;
    }

    private static void ExecutePackedBlockRegion(
        nint queue,
        nint source,
        nint destination,
        in BlockRegionCopyPlan plan)
    {
        var from = GetBlockRegionFootprint(
            texture: source,
            width: plan.Columns,
            height: plan.Rows,
            rows: plan.Rows,
            rowBytes: plan.RowBytes,
            total: out var fromBytes);

        var to = GetBlockRegionFootprint(
            texture: destination,
            width: plan.TexelWidth,
            height: plan.TexelHeight,
            rows: plan.Rows,
            rowBytes: plan.RowBytes,
            total: out var toBytes);

        if (from.Footprint.RowPitch != to.Footprint.RowPitch)
        {
            throw new InvalidOperationException(message: "IRX block region bridge row pitches differ.");
        }

        using var utility = AcquireUtilityContext(
            uploadBytes: 0,
            descriptorCount: 0);

        nint scratch = 0;

        try
        {
            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(
                        bytes: Math.Max(
                            val1: fromBytes,
                            val2: toBytes)),
                    heapKind: 1,
                    state: CopyDestination,
                    output: &scratch),
                operation: "IRX block region scratch");

            RequireHostObject(
                value: scratch,
                name: "IRX block region scratch");

            var commands = (ID3D12GraphicsCommandList*)utility.List;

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
                SubresourceIndex = 0
            };

            // D3D12_BOX and the validated LinearCopyBox are six sequential UINTs.
            var box = new LinearCopyBox
            {
                Left = plan.SourceX, Top = plan.SourceY, Right = plan.SourceX + plan.Columns,
                Bottom = plan.SourceY + plan.Rows, Back = 1
            };

            if (sizeof(LinearCopyBox) != sizeof(D3D12_BOX))
            {
                throw new InvalidOperationException(message: "IRX native copy box ABI mismatch.");
            }

            TransitionHostResource(
                list: utility.List,
                resource: source,
                before: 0,
                after: CopySource,
                subresource: plan.SourceSubresource);

            TransitionHostResource(
                list: utility.List,
                resource: destination,
                before: 0,
                after: CopyDestination,
                subresource: 0);

            commands->CopyTextureRegion(
                pDst: &sourceBuffer,
                DstX: 0,
                DstY: 0,
                DstZ: 0,
                pSrc: &sourceLocation,
                pSrcBox: (D3D12_BOX*)&box);

            TransitionHostResource(
                list: utility.List,
                resource: scratch,
                before: CopyDestination,
                after: CopySource);

            commands->CopyTextureRegion(
                pDst: &destinationLocation,
                DstX: plan.DestinationX,
                DstY: plan.DestinationY,
                DstZ: 0,
                pSrc: &destinationBuffer,
                pSrcBox: null);

            TransitionHostResource(
                list: utility.List,
                resource: source,
                before: CopySource,
                after: 0,
                subresource: plan.SourceSubresource);

            TransitionHostResource(
                list: utility.List,
                resource: destination,
                before: CopyDestination,
                after: 0,
                subresource: 0);

            utility.SubmitAndWait(queue: queue);

            CheckHostResult(
                resultCode: _host->GetDeviceRemovedReason(),
                operation: "IRX block region device status");
        }
        finally
        {
            ReleaseHostObject(value: scratch);
        }
    }
}
