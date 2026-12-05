// SPDX-License-Identifier: GPL-3.0-or-later
// Ordered bit-preserving packed-to-BC rectangular copies through native footprints.

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Compute;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static bool TryRecordBlockRegionCopy(nint self, nint destination, uint x, uint y, uint z,
        nint source, nint box)
    {
        if (z != 0 || box == 0 || !TryReadLinearCopyLocation(source, out var from) ||
            !TryReadLinearCopyLocation(destination, out var to) || from.Kind != 0 || to.Kind != 0 ||
            from.Resource == to.Resource || !IsResource(from.Resource) || !IsResource(to.Resource) ||
            !TryReadLinearCopyBox(box, out var region))
        {
            return false;
        }

        var input = (ResourceObject*)from.Resource;
        var output = (ResourceObject*)to.Resource;

        if (!BlockRegionCopyPolicy.TryPlan(input->Description, from.SubresourceIndex, output->Description,
                to.SubresourceIndex, x, y, region, out var plan))
        {
            return false;
        }

        if (!TryProveTextureTransferBacking(input, output, out var proof, out var reason,
                allowPrivateDestination: true) || proof?.DestinationKind == ReservedTransferBacking)
        {
            ReportBlockRegionAdmissionFailure($"backing: {reason}");

            return false;
        }

        if (!TryRecordGpuTextureTransfer(self, output, input,
                subresources: new GpuTextureSubresourceCopy(from.SubresourceIndex, to.SubresourceIndex),
                backingProof: proof, blockRegion: plan))
        {
            ReportBlockRegionAdmissionFailure($"ordered transfer: listType={*(uint*)(self + 0x10)}");

            return false;
        }

        return true;
    }

    private static long _blockRegionAdmissionFailures;

    private static void ReportBlockRegionAdmissionFailure(string reason)
    {
        var count = Interlocked.Increment(ref _blockRegionAdmissionFailures);

        if (count <= 4 || (count & (count - 1)) == 0)
        {
            Console.Error.WriteLine($"[graphics] IRX-BC-REGION admission #{count}: {reason}.");
        }
    }

    private static bool IsCurrentBlockRegionBacking(ResourceObject* source, ResourceObject* destination,
        TextureTransferBackingProof? proof)
    {
        if (proof is not null)
        {
            return IsTextureTransferBackingCurrent(source, destination, proof);
        }

        return HasOwnedTextureBacking(source) && HasOwnedTextureBacking(destination) &&
               ResourceFootprint(source->Description, out var sourceFootprint) &&
               ResourceFootprint(destination->Description, out var destinationFootprint) &&
               MaximumDepthDisjointVirtualRanges(source->Address, sourceFootprint.Size,
                   destination->Address, destinationFootprint.Size);
    }

    private static void ExecuteBlockRegionTransfer(nint queue, GpuTextureTransfer transfer, BlockRegionCopyPlan plan)
    {
        // The common transfer router already checked retained generations and backing proof.
        var source = (ResourceObject*)transfer.Source;
        var destination = (ResourceObject*)transfer.Destination;
        var box = new LinearCopyBox
        {
            Left = plan.SourceX, Top = plan.SourceY, Right = plan.SourceX + plan.Columns,
            Bottom = plan.SourceY + plan.Rows, Back = 1
        };

        if (!BlockRegionCopyPolicy.TryPlan(source->Description, plan.SourceSubresource, destination->Description,
                0, plan.DestinationX, plan.DestinationY, box, out var current) || current != plan ||
            !IsCurrentBlockRegionBacking(source, destination, transfer.BackingProof))
        {
            Environment.FailFast("[graphics] IRX block region layout or backing changed before execution.");
        }

        if (!TryReadDecorationProducer(transfer.Source, plan.SourceSubresource, queue, out var sourceDiagnostic) ||
            source->HostResource == 0)
        {
            if (TryOmitUnavailableProducer("BlockRegionCopy", "packed source producer not ready"))
            {
                return;
            }

            Environment.FailFast("[graphics] IRX block region packed source producer not ready.");
        }

        var sourceHost = source->HostResource;
        CheckHostResult(MaterializeHostResource(transfer.Destination, out var destinationHost),
            "IRX block region destination");
        RequireHostObject(destinationHost, "IRX block region destination");

        if (sourceHost == destinationHost || !ResourceFootprint(destination->Description, out var footprint))
        {
            Environment.FailFast("[graphics] IRX block region alias or destination footprint invalid.");

            return;
        }

        ReserveGpuWritableBacking(destination, footprint.Size, true);

        if (!IsCurrentBlockRegionBacking(source, destination, transfer.BackingProof))
        {
            Environment.FailFast("[graphics] IRX block region backing changed during materialization.");
        }

        var key = (transfer.Destination, transfer.DestinationGeneration);
        PendingRegionImage? pending;
        var diagnostic = sourceDiagnostic;

        lock (TextureSubresourceWriterGate)
        {
            if (PendingRegionImages.TryGetValue(key, out pending))
            {
                if (pending.Host != destinationHost || pending.Queue != queue ||
                    !MatchesRegionDestinationProof(pending.Backing, transfer.BackingProof))
                {
                    if (TryOmitUnavailableProducer("BlockRegionCopy", "pending atlas belongs to another backing or queue"))
                    {
                        return;
                    }

                    Environment.FailFast("[graphics] IRX block region pending atlas authority changed.");
                }
            }
            else
            {
                if (!CheckDecorationDestination(transfer.Destination, 0, queue, out var destinationDiagnostic))
                {
                    if (TryOmitUnavailableProducer("BlockRegionCopy", "destination authority unavailable"))
                    {
                        return;
                    }

                    Environment.FailFast("[graphics] IRX block region destination authority unavailable.");
                }

                diagnostic |= destinationDiagnostic;

                // Existing complete content permits an ordered partial overwrite. Otherwise
                // track exact coverage in compressed blocks, not texels, until complete.
                if (!TryReadDecorationProducer(transfer.Destination, 0, queue, out _))
                {
                    if (PendingRegionImages.Count >= MaximumPendingRegionImages)
                    {
                        if (TryOmitUnavailableProducer("BlockRegionCopy", "pending image budget exhausted"))
                        {
                            return;
                        }

                        Environment.FailFast("[graphics] IRX block region pending image budget exhausted.");
                    }

                    pending = new PendingRegionImage(destinationHost, queue, plan.DestinationWidth / 4,
                        plan.DestinationHeight / 4, transfer.BackingProof);
                    PendingRegionImages.Add(key, pending);
                }
            }
        }

        ExecutePackedBlockRegion(queue, sourceHost, destinationHost, plan);

        if (!IsResource(transfer.Source) || !IsResource(transfer.Destination) ||
            source->Generation != transfer.SourceGeneration || destination->Generation != transfer.DestinationGeneration ||
            source->HostResource != sourceHost || destination->HostResource != destinationHost ||
            !IsCurrentBlockRegionBacking(source, destination, transfer.BackingProof))
        {
            Environment.FailFast("[graphics] IRX block region authority changed after GPU submission.");
        }

        lock (TextureSubresourceWriterGate)
        {
            if (pending != null)
            {
                if (!PendingRegionImages.TryGetValue(key, out var live) || !ReferenceEquals(live, pending))
                {
                    Environment.FailFast("[graphics] IRX block region coverage ownership changed.");
                }

                pending.Diagnostic |= diagnostic;
                diagnostic = pending.Diagnostic;

                if (!pending.Add(new RegionSampleCompiler.Region(plan.DestinationX / 4, plan.DestinationY / 4,
                        plan.Columns, plan.Rows)))
                {
                    return;
                }

                _ = PendingRegionImages.Remove(key);
            }

            if (diagnostic)
            {
                MarkDecorationDiagnosticWrite(queue, transfer.Destination, 0);
            }
            else
            {
                PublishCompleteColorMip(queue, transfer.Destination, 0);
            }
        }

        TraceGraphicsSuccess($"[graphics] IRX-BC-REGION full atlas authority published; diagnostic={diagnostic}.");
    }

    private static D3D12_PLACED_SUBRESOURCE_FOOTPRINT GetBlockRegionFootprint(nint texture, uint width,
        uint height, uint rows, uint rowBytes, out ulong total)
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
        _host->GetCopyableFootprints(&description, 0, 1, 0, &footprint, &actualRows, &actualRowBytes, &required);

        if (actualRows != rows || actualRowBytes != rowBytes || footprint.Offset != 0 ||
            footprint.Footprint.Width != width || footprint.Footprint.Height != height ||
            footprint.Footprint.Depth != 1 || footprint.Footprint.RowPitch < rowBytes ||
            footprint.Footprint.RowPitch % 256 != 0 || required == 0 || required > 64UL << 20 ||
            (ulong)(rows - 1) * footprint.Footprint.RowPitch + rowBytes > required)
        {
            throw new InvalidOperationException("IRX block region native footprint contract failed.");
        }

        total = required;

        return footprint;
    }

    private static void ExecutePackedBlockRegion(nint queue, nint source, nint destination, in BlockRegionCopyPlan plan)
    {
        var from = GetBlockRegionFootprint(source, plan.Columns, plan.Rows, plan.Rows, plan.RowBytes, out var fromBytes);
        var to = GetBlockRegionFootprint(destination, plan.TexelWidth, plan.TexelHeight, plan.Rows, plan.RowBytes,
            out var toBytes);

        if (from.Footprint.RowPitch != to.Footprint.RowPitch)
        {
            throw new InvalidOperationException("IRX block region bridge row pitches differ.");
        }

        using var utility = AcquireUtilityContext(0, 0);
        nint scratch = 0;

        try
        {
            CheckHostResult(CreateHostResource(HostBufferDescription(Math.Max(fromBytes, toBytes)), 1,
                CopyDestination, &scratch), "IRX block region scratch");
            RequireHostObject(scratch, "IRX block region scratch");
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
                throw new InvalidOperationException("IRX native copy box ABI mismatch.");
            }

            TransitionHostResource(utility.List, source, 0, CopySource, plan.SourceSubresource);
            TransitionHostResource(utility.List, destination, 0, CopyDestination, 0);
            commands->CopyTextureRegion(&sourceBuffer, 0, 0, 0, &sourceLocation, (D3D12_BOX*)&box);
            TransitionHostResource(utility.List, scratch, CopyDestination, CopySource);
            commands->CopyTextureRegion(&destinationLocation, plan.DestinationX, plan.DestinationY, 0,
                &destinationBuffer, null);
            TransitionHostResource(utility.List, source, CopySource, 0, plan.SourceSubresource);
            TransitionHostResource(utility.List, destination, CopyDestination, 0, 0);
            utility.SubmitAndWait(queue);
            CheckHostResult(_host->GetDeviceRemovedReason(), "IRX block region device status");
        }
        finally
        {
            ReleaseHostObject(scratch);
        }
    }
}
