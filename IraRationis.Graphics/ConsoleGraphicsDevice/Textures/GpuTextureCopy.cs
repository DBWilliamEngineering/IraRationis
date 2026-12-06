/*
 * @file GpuTextureCopy.cs
 * @description Copies and resolves same-queue color textures through the host graphics queue.
 * @author Damon William
 * @date 2026-11-29
 */

using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static bool TryRecordWholeGpuTextureCopy(nint self, nint destination, nint source)
    {
        if (source == destination || !IsResource(source) || !IsResource(destination))
        {
            return false;
        }

        var sourceObject = (ResourceObject*)source;
        var destinationObject = (ResourceObject*)destination;
        var from = sourceObject->Description;
        var to = destinationObject->Description;

        if (CanCopyDepthStencil(from, to))
        {
            return TryRecordDepthStencilTransfer(self, destinationObject, sourceObject, null);
        }

        var storageFormat = HostTextureViewFormats.BackingFormat(from);

        if (!IsGpuCopyColorSurface(to) ||
            from.Width != to.Width || from.Height != to.Height ||
            from.MipLevels != to.MipLevels || from.DepthOrArraySize != to.DepthOrArraySize ||
            storageFormat != HostTextureViewFormats.BackingFormat(to) ||
            !HostTextureViewFormats.TryGetColorCopyFormat(storageFormat, out _))
        {
            return false;
        }

        if (!IsGpuCopyColorSurface(from))
        {
            return TryRecordCpuOriginTextureCopy(self, destinationObject, sourceObject);
        }

        // Preserve the existing single-surface contract. The expanded path requires
        // a stable disjoint physical mapping or two owned allocations.
        TextureTransferBackingProof? proof = null;
        if ((from.MipLevels > 1 || from.DepthOrArraySize > 1) &&
            (!TryProveTextureTransferBacking(sourceObject, destinationObject, out proof, out _, true) ||
             proof?.DestinationKind == ReservedTransferBacking))
        {
            return false;
        }

        return TryRecordGpuTextureTransfer(self, destinationObject, sourceObject, backingProof: proof);
    }

    private static bool TryRecordGpuTextureResolve(nint self, nint destination, uint destinationSubresource,
        nint source, uint sourceSubresource, uint format)
    {
        if (_host == null || source == destination || !IsResource(source) || !IsResource(destination))
        {
            return false;
        }

        var sourceObject = (ResourceObject*)source;
        var destinationObject = (ResourceObject*)destination;

        return MultisampleColorPolicy.CanResolve(sourceObject->Description, sourceSubresource,
                   destinationObject->Description, destinationSubresource, format) &&
               !IsColorLutCpuTextureShape(destinationObject->Description) &&
               SupportsHostTextureAccess(format, D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_MULTISAMPLE_RESOLVE) &&
               TryRecordGpuTextureTransfer(self, destinationObject, sourceObject, format);
    }

    private static bool TryRecordGpuTextureTransfer(nint self, ResourceObject* destination, ResourceObject* source,
        uint resolveFormat = 0, GpuTextureSubresourceCopy? subresources = null,
        TextureSource? decorationInput = null, TextureSource? decorationOutput = null,
        TextureTransferBackingProof? backingProof = null, BlockCopyPlan? blockCopy = null,
        BlockRegionCopyPlan? blockRegion = null, bool cpuOrigin = false, bool depthStencil = false)
    {
        if (Host(self) == 0 || !CanExecuteDirectCompute(self) ||
            (resolveFormat != 0 && *(uint*)(self + 0x10) != GuestDirectKind) ||
            source->Address == 0 || destination->Address == 0 ||
            !ResourceFootprint(source->Description, out var sourceFootprint) ||
            !ResourceFootprint(destination->Description, out var destinationFootprint) ||
            sourceFootprint.Size == 0 || destinationFootprint.Size == 0 ||
            sourceFootprint.Size > ulong.MaxValue - source->Address ||
            destinationFootprint.Size > ulong.MaxValue - destination->Address ||
            (source->Address < destination->Address + destinationFootprint.Size &&
             destination->Address < source->Address + sourceFootprint.Size))
        {
            return false;
        }

        var state = StateFor(self);

        if (state.MemoryBoundaries.Count >= MaximumMemoryOperations)
        {
            return false;
        }

        state.RetainObject((nint)source);
        state.RetainObject((nint)destination);

        var transfer = new GpuTextureTransfer((nint)source, source->Generation, (nint)destination,
            destination->Generation, resolveFormat, subresources, decorationInput, decorationOutput, backingProof,
            blockCopy, blockRegion, cpuOrigin, depthStencil);

        SealMemoryBoundary(self, state, null, null, new DeferredCopy(0, 0, 0, GpuTexture: transfer));

        return true;
    }

    private static bool IsGpuCopyColorSurface(in ResourceDescription description)
    {
        const uint colorWrite = (uint)(D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET |
                                       D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS);

        return Texture2DGeometry.TryGetExtent(description, 0, out _, out _) &&
               (description.Flags & colorWrite) != 0 && !IsColorLutCpuTextureShape(description);
    }

    private static void ExecuteGpuTextureTransfer(nint queue, GpuTextureTransfer transfer)
    {
        const uint allSubresources = uint.MaxValue;
        var resolve = transfer.ResolveFormat != (uint)DXGI_FORMAT.DXGI_FORMAT_UNKNOWN;
        var operation = resolve
            ? "GPU multisample resolve"
            : transfer.Subresources.HasValue
                ? "GPU texture mip copy"
                : "GPU texture copy";

        if (queue == 0 || !IsResource(transfer.Source) || !IsResource(transfer.Destination) ||
            ((ResourceObject*)transfer.Source)->Generation != transfer.SourceGeneration ||
            ((ResourceObject*)transfer.Destination)->Generation != transfer.DestinationGeneration)
        {
            Environment.FailFast($"[graphics] {operation} requires retained source and destination generations.");
        }

        if (transfer.DecorationInput is { } input)
        {
            if (transfer.DecorationOutput is not { } output || !IsTextureSourceCurrent(input) ||
                !IsTextureSourceCurrent(output))
            {
                Environment.FailFast("[graphics] R18 DecorationCopy descriptors changed before submission.");
            }
        }

        if (transfer.BackingProof is { } proof &&
            !IsTextureTransferBackingCurrent((ResourceObject*)transfer.Source,
                (ResourceObject*)transfer.Destination, proof))
        {
            Environment.FailFast("[graphics] R19 texture transfer physical mapping changed before submission.");
        }

        if (transfer.DepthStencil)
        {
            ExecuteDepthStencilCopy(queue, transfer);

            return;
        }

        if (transfer.CpuOrigin)
        {
            ExecuteCpuOriginTextureCopy(queue, transfer);

            return;
        }

        if (transfer.BlockRegion is { } blockRegion)
        {
            ExecuteBlockRegionTransfer(queue, transfer, blockRegion);

            return;
        }

        var source = ((ResourceObject*)transfer.Source)->HostResource;
        var sourceWriter = transfer.Subresources is { } selected
            ? GetColorSubresourceWriter(transfer.Source, selected.Source)
            : GetResourceWriterQueue(transfer.Source);
        var destinationWriter = transfer.Subresources is { } selectedDestination
            ? GetColorSubresourceWriter(transfer.Destination, selectedDestination.Destination)
            : GetResourceWriterQueue(transfer.Destination);

        var diagnosticTransfer = false;
        var validSource = sourceWriter == queue;
        var validDestination = destinationWriter == 0 || destinationWriter == queue;

        if (transfer.Subresources is { } selectedMips)
        {
            validSource = TryReadDecorationProducer(transfer.Source, selectedMips.Source, queue, out var sourceDiagnostic);
            // A cropped copy into the entire destination establishes that subresource.
            // A partial overwrite must preserve previously established contents outside the box.
            bool destinationDiagnostic;
            if (selectedMips.Region is { CoversDestination: false })
            {
                validDestination = TryReadDecorationProducer(transfer.Destination, selectedMips.Destination, queue,
                    out destinationDiagnostic);
            }
            else
            {
                validDestination = CheckDecorationDestination(transfer.Destination, selectedMips.Destination, queue,
                    out destinationDiagnostic);
            }

            diagnosticTransfer = sourceDiagnostic || destinationDiagnostic;

            if (diagnosticTransfer && transfer.DecorationInput == null && !transfer.BlockCopy.HasValue)
            {
                // Ordinary copies may never turn approximate producers into authoritative data.
                validSource = false;
            }
        }
        else if (!resolve)
        {
            validSource = CheckWholeColorTransfer(transfer.Source, queue, true);
            validDestination = CheckWholeColorTransfer(transfer.Destination, queue, false);
        }

        if (source == 0 || !validSource || !validDestination)
        {
            RefuseUnavailableProducer("GpuTextureTransfer", $"{operation} coherence refused at submission: " +
                                      $"sourceGeneration={transfer.SourceGeneration}; sourceHost=0x{source:X}; " +
                                      $"sourceMip={transfer.Subresources?.Source.ToString() ?? "all"}; sourceWriter=0x{sourceWriter:X}; " +
                                      $"destinationGeneration={transfer.DestinationGeneration}; " +
                                      $"destinationMip={transfer.Subresources?.Destination.ToString() ?? "all"}; " +
                                      $"destinationWriter=0x{destinationWriter:X}; queue=0x{queue:X}. " +
                                      "A host allocation or diagnostic mesh dispatch does not prove valid source contents.");

            return;
        }

        var result = MaterializeHostResource(transfer.Destination, out var destination);

        if (result < 0 || destination == 0 || destination == source)
        {
            Environment.FailFast(
                $"[graphics] {operation} could not materialize a distinct destination, HRESULT=0x{result:X8}.");
        }

        var sourceSubresource = transfer.Subresources?.Source ?? allSubresources;
        var destinationSubresource = transfer.Subresources?.Destination ?? allSubresources;
        var to = (ResourceObject*)transfer.Destination;

        if (!ResourceFootprint(to->Description, out var footprint))
        {
            throw new InvalidOperationException("GPU texture transfer destination footprint unavailable.");
        }

        ReserveGpuWritableBacking(to, footprint.Size, true);

        if (transfer.BackingProof is { } beforeCopy &&
            !IsTextureTransferBackingCurrent((ResourceObject*)transfer.Source, to, beforeCopy))
        {
            Environment.FailFast("[graphics] Texture copy backing changed during destination preparation.");
        }

        if (transfer.BlockCopy is { } block)
        {
            var from = (ResourceObject*)transfer.Source;

            if (!BlockCopyPolicy.TryPlan(from->Description, sourceSubresource, to->Description,
                    destinationSubresource, out var current) || current != block)
            {
                throw new InvalidOperationException("IRX block copy shape changed before submission.");
            }

            ExecuteBlockMipCopy(queue, source, destination, block);
        }
        else
        {
            const uint common = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON;
            using var utility = AcquireUtilityContext(0, 0);
            var list = utility.List;
            var sourceState = resolve ? (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RESOLVE_SOURCE : CopySource;
            var destinationState =
                resolve ? (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RESOLVE_DEST : CopyDestination;

            TransitionHostResource(list, source, common, sourceState, sourceSubresource);
            TransitionHostResource(list, destination, common, destinationState, destinationSubresource);

            var native = (ID3D12GraphicsCommandList*)list;

            if (resolve)
            {
                native->ResolveSubresource((ID3D12Resource*)destination, 0, (ID3D12Resource*)source, 0,
                    (DXGI_FORMAT)transfer.ResolveFormat);
            }
            else if (transfer.Subresources is { } subresources)
            {
                RecordGpuTextureSubresourceCopy(native, destination, source, subresources);
            }
            else
            {
                native->CopyResource((ID3D12Resource*)destination, (ID3D12Resource*)source);
            }

            TransitionHostResource(list, destination, destinationState, common, destinationSubresource);
            TransitionHostResource(list, source, sourceState, common, sourceSubresource);

            utility.SubmitAndWait(queue);
        }

        if (transfer.BackingProof is { } afterCopy &&
            !IsTextureTransferBackingCurrent((ResourceObject*)transfer.Source, to, afterCopy))
        {
            Environment.FailFast("[graphics] Texture copy backing changed before publication.");
        }

        if (diagnosticTransfer)
        {
            MarkDecorationDiagnosticWrite(queue, transfer.Destination, destinationSubresource);
        }
        else if (transfer.Subresources.HasValue &&
                 SupportsColorSubresourceTracking(((ResourceObject*)transfer.Destination)->Description))
        {
            MarkSubmittedColorSubresources(queue, new AttachmentWrite(0, transfer.Destination,
                destinationSubresource, 1));
        }
        else
        {
            MarkGpuWrite(transfer.Destination, queue);
        }

        if (transfer.DecorationInput != null)
        {
            Interlocked.Increment(ref _dispatches);
            TraceGraphicsSuccess($"[graphics] IRX-GFX-COMPUTE-R22: GPU COMPLETED identity copy mip " +
                                 $"{sourceSubresource} -> {destinationSubresource}; diagnostic={diagnosticTransfer}; " +
                                 "content not readback-verified.");
        }

        if (transfer.BlockCopy is { } completed)
        {
            TraceGraphicsSuccess(
                $"[graphics] IRX-BC-COPY GPU COMPLETED: format={completed.SourceFormat}->{completed.DestinationFormat}; "
                +
                $"subresources={sourceSubresource}->{destinationSubresource}; bytes={(ulong)completed.Rows * completed.RowBytes}; "
                +
                $"diagnostic={diagnosticTransfer}.");
        }

        TraceGraphicsSuccess($"[graphics] Ordered {operation} completed.");
    }
}
