// /*
//  * @file GpuTextureCopy.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\GpuTextureCopy.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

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
    private static bool TryRecordWholeGpuTextureCopy(
        nint self,
        nint destination,
        nint source)
    {
        if (source == destination || !IsResource(value: source) || !IsResource(value: destination))
        {
            return false;
        }

        var sourceObject = (ResourceObject*)source;
        var destinationObject = (ResourceObject*)destination;
        var from = sourceObject->Description;
        var to = destinationObject->Description;

        if (CanCopyDepthStencil(
                source: from,
                destination: to))
        {
            return TryRecordDepthStencilTransfer(
                self: self,
                destination: destinationObject,
                source: sourceObject,
                planes: null);
        }

        var storageFormat = HostTextureViewFormats.BackingFormat(guest: from);

        if (!IsGpuCopyColorSurface(description: to)
            || from.Width != to.Width
            || from.Height != to.Height
            || from.MipLevels != to.MipLevels
            || from.DepthOrArraySize != to.DepthOrArraySize
            || storageFormat != HostTextureViewFormats.BackingFormat(guest: to)
            || !HostTextureViewFormats.TryGetColorCopyFormat(
                storage: storageFormat,
                format: out var _))
        {
            return false;
        }

        if (!IsGpuCopyColorSurface(description: from))
        {
            return TryRecordCpuOriginTextureCopy(
                self: self,
                destination: destinationObject,
                source: sourceObject);
        }

        // Preserve the existing single-surface contract. The expanded path requires
        // a stable disjoint physical mapping or two owned allocations.
        TextureTransferBackingProof? proof = null;

        if ((from.MipLevels > 1 || from.DepthOrArraySize > 1)
            && (!TryProveTextureTransferBacking(
                    source: sourceObject,
                    destination: destinationObject,
                    proof: out proof,
                    reason: out var _,
                    allowPrivateDestination: true)
                || proof?.DestinationKind == ReservedTransferBacking))
        {
            return false;
        }

        return TryRecordGpuTextureTransfer(
            self: self,
            destination: destinationObject,
            source: sourceObject,
            backingProof: proof);
    }

    private static bool TryRecordGpuTextureResolve(
        nint self,
        nint destination,
        uint destinationSubresource,
        nint source,
        uint sourceSubresource,
        uint format)
    {
        if (_host == null || source == destination || !IsResource(value: source) || !IsResource(value: destination))
        {
            return false;
        }

        var sourceObject = (ResourceObject*)source;
        var destinationObject = (ResourceObject*)destination;

        return MultisampleColorPolicy.CanResolve(
                source: sourceObject->Description,
                sourceSubresource: sourceSubresource,
                destination: destinationObject->Description,
                destinationSubresource: destinationSubresource,
                format: format)
            && !IsColorLutCpuTextureShape(description: destinationObject->Description)
            && SupportsHostTextureAccess(
                format: format,
                requiredSupport: D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_MULTISAMPLE_RESOLVE)
            && TryRecordGpuTextureTransfer(
                self: self,
                destination: destinationObject,
                source: sourceObject,
                resolveFormat: format);
    }

    private static bool TryRecordGpuTextureTransfer(
        nint self,
        ResourceObject* destination,
        ResourceObject* source,
        uint resolveFormat = 0,
        GpuTextureSubresourceCopy? subresources = null,
        TextureSource? decorationInput = null,
        TextureSource? decorationOutput = null,
        TextureTransferBackingProof? backingProof = null,
        BlockCopyPlan? blockCopy = null,
        BlockRegionCopyPlan? blockRegion = null,
        bool cpuOrigin = false,
        bool depthStencil = false)
    {
        if (Host(value: self) == 0
            || !CanExecuteDirectCompute(list: self)
            || (resolveFormat != 0 && *(uint*)(self + 0x10) != GuestDirectKind)
            || source->Address == 0
            || destination->Address == 0
            || !ResourceFootprint(
                description: source->Description,
                info: out var sourceFootprint)
            || !ResourceFootprint(
                description: destination->Description,
                info: out var destinationFootprint)
            || sourceFootprint.Size == 0
            || destinationFootprint.Size == 0
            || sourceFootprint.Size > ulong.MaxValue - source->Address
            || destinationFootprint.Size > ulong.MaxValue - destination->Address
            || (source->Address < destination->Address + destinationFootprint.Size
                && destination->Address < source->Address + sourceFootprint.Size))
        {
            return false;
        }

        var state = StateFor(self: self);

        if (state.MemoryBoundaries.Count >= MaximumMemoryOperations)
        {
            return false;
        }

        state.RetainObject(value: (nint)source);
        state.RetainObject(value: (nint)destination);

        var transfer = new GpuTextureTransfer(
            Source: (nint)source,
            SourceGeneration: source->Generation,
            Destination: (nint)destination,
            DestinationGeneration: destination->Generation,
            ResolveFormat: resolveFormat,
            Subresources: subresources,
            DecorationInput: decorationInput,
            DecorationOutput: decorationOutput,
            BackingProof: backingProof,
            BlockCopy: blockCopy,
            BlockRegion: blockRegion,
            CpuOrigin: cpuOrigin,
            DepthStencil: depthStencil);

        SealMemoryBoundary(
            self: self,
            state: state,
            write: null,
            wait: null,
            copy: new DeferredCopy(
                Destination: 0,
                Source: 0,
                Size: 0,
                GpuTexture: transfer));

        return true;
    }

    private static bool IsGpuCopyColorSurface(
        in ResourceDescription description)
    {
        const uint colorWrite = (uint)(D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET
            | D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS);

        return Texture2DGeometry.TryGetExtent(
                description: description,
                subresource: 0,
                width: out var _,
                height: out var _)
            && (description.Flags & colorWrite) != 0
            && !IsColorLutCpuTextureShape(description: description);
    }

    private static void ExecuteGpuTextureTransfer(
        nint queue,
        GpuTextureTransfer transfer)
    {
        const uint allSubresources = uint.MaxValue;
        var resolve = transfer.ResolveFormat != (uint)DXGI_FORMAT.DXGI_FORMAT_UNKNOWN;

        var operation = resolve
            ? "GPU multisample resolve"
            : transfer.Subresources.HasValue
                ? "GPU texture mip copy"
                : "GPU texture copy";

        if (queue == 0
            || !IsResource(value: transfer.Source)
            || !IsResource(value: transfer.Destination)
            || ((ResourceObject*)transfer.Source)->Generation != transfer.SourceGeneration
            || ((ResourceObject*)transfer.Destination)->Generation != transfer.DestinationGeneration)
        {
            Environment.FailFast(
                message: $"[graphics] {operation} requires retained source and destination generations.");
        }

        if (transfer.DecorationInput is { } input)
        {
            if (transfer.DecorationOutput is not { } output
                || !IsTextureSourceCurrent(source: input)
                || !IsTextureSourceCurrent(source: output))
            {
                Environment.FailFast(message: "[graphics] R18 DecorationCopy descriptors changed before submission.");
            }
        }

        if (transfer.BackingProof is { } proof
            && !IsTextureTransferBackingCurrent(
                source: (ResourceObject*)transfer.Source,
                destination: (ResourceObject*)transfer.Destination,
                proof: proof))
        {
            Environment.FailFast(
                message: "[graphics] R19 texture transfer physical mapping changed before submission.");
        }

        if (transfer.DepthStencil)
        {
            ExecuteDepthStencilCopy(
                queue: queue,
                transfer: transfer);

            return;
        }

        if (transfer.CpuOrigin)
        {
            ExecuteCpuOriginTextureCopy(
                queue: queue,
                transfer: transfer);

            return;
        }

        if (transfer.BlockRegion is { } blockRegion)
        {
            ExecuteBlockRegionTransfer(
                queue: queue,
                transfer: transfer,
                plan: blockRegion);

            return;
        }

        var source = ((ResourceObject*)transfer.Source)->HostResource;

        var sourceWriter = transfer.Subresources is { } selected
            ? GetColorSubresourceWriter(
                value: transfer.Source,
                subresource: selected.Source)
            : GetResourceWriterQueue(resource: transfer.Source);

        var destinationWriter = transfer.Subresources is { } selectedDestination
            ? GetColorSubresourceWriter(
                value: transfer.Destination,
                subresource: selectedDestination.Destination)
            : GetResourceWriterQueue(resource: transfer.Destination);

        var diagnosticTransfer = false;
        var validSource = sourceWriter == queue;
        var validDestination = destinationWriter == 0 || destinationWriter == queue;

        if (transfer.Subresources is { } selectedMips)
        {
            validSource = TryReadDecorationProducer(
                resource: transfer.Source,
                subresource: selectedMips.Source,
                queue: queue,
                diagnostic: out var sourceDiagnostic);

            // A cropped copy into the entire destination establishes that subresource.
            // A partial overwrite must preserve previously established contents outside the box.
            bool destinationDiagnostic;

            if (selectedMips.Region is { CoversDestination: false })
            {
                validDestination = TryReadDecorationProducer(
                    resource: transfer.Destination,
                    subresource: selectedMips.Destination,
                    queue: queue,
                    diagnostic: out destinationDiagnostic);
            }
            else
            {
                validDestination = CheckDecorationDestination(
                    resource: transfer.Destination,
                    subresource: selectedMips.Destination,
                    queue: queue,
                    diagnostic: out destinationDiagnostic);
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
            validSource = CheckWholeColorTransfer(
                value: transfer.Source,
                queue: queue,
                requireProducer: true);

            validDestination = CheckWholeColorTransfer(
                value: transfer.Destination,
                queue: queue,
                requireProducer: false);
        }

        if (source == 0 || !validSource || !validDestination)
        {
            RefuseUnavailableProducer(
                family: "GpuTextureTransfer",
                reason: $"{operation} coherence refused at submission: "
                + $"sourceGeneration={transfer.SourceGeneration}; sourceHost=0x{source:X}; "
                + $"sourceMip={transfer.Subresources?.Source.ToString() ?? "all"}; sourceWriter=0x{sourceWriter:X}; "
                + $"destinationGeneration={transfer.DestinationGeneration}; "
                + $"destinationMip={transfer.Subresources?.Destination.ToString() ?? "all"}; "
                + $"destinationWriter=0x{destinationWriter:X}; queue=0x{queue:X}. "
                + "A host allocation or diagnostic mesh dispatch does not prove valid source contents.");

            return;
        }

        var result = MaterializeHostResource(
            value: transfer.Destination,
            host: out var destination);

        if (result < 0 || destination == 0 || destination == source)
        {
            Environment.FailFast(
                message:
                $"[graphics] {operation} could not materialize a distinct destination, HRESULT=0x{result:X8}.");
        }

        var sourceSubresource = transfer.Subresources?.Source ?? allSubresources;
        var destinationSubresource = transfer.Subresources?.Destination ?? allSubresources;
        var to = (ResourceObject*)transfer.Destination;

        if (!ResourceFootprint(
                description: to->Description,
                info: out var footprint))
        {
            throw new InvalidOperationException(message: "GPU texture transfer destination footprint unavailable.");
        }

        ReserveGpuWritableBacking(
            resource: to,
            bytes: footprint.Size,
            force: true);

        if (transfer.BackingProof is { } beforeCopy
            && !IsTextureTransferBackingCurrent(
                source: (ResourceObject*)transfer.Source,
                destination: to,
                proof: beforeCopy))
        {
            Environment.FailFast(message: "[graphics] Texture copy backing changed during destination preparation.");
        }

        if (transfer.BlockCopy is { } block)
        {
            var from = (ResourceObject*)transfer.Source;

            if (!BlockCopyPolicy.TryPlan(
                    source: from->Description,
                    sourceSubresource: sourceSubresource,
                    destination: to->Description,
                    destinationSubresource: destinationSubresource,
                    plan: out var current)
                || current != block)
            {
                throw new InvalidOperationException(message: "IRX block copy shape changed before submission.");
            }

            ExecuteBlockMipCopy(
                queue: queue,
                source: source,
                destination: destination,
                plan: block);
        }
        else
        {
            const uint common = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON;

            using var utility = AcquireUtilityContext(
                uploadBytes: 0,
                descriptorCount: 0);

            var list = utility.List;

            var sourceState = resolve
                ? (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RESOLVE_SOURCE
                : CopySource;

            var destinationState =
                resolve
                    ? (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RESOLVE_DEST
                    : CopyDestination;

            TransitionHostResource(
                list: list,
                resource: source,
                before: common,
                after: sourceState,
                subresource: sourceSubresource);

            TransitionHostResource(
                list: list,
                resource: destination,
                before: common,
                after: destinationState,
                subresource: destinationSubresource);

            var native = (ID3D12GraphicsCommandList*)list;

            if (resolve)
            {
                native->ResolveSubresource(
                    pDstResource: (ID3D12Resource*)destination,
                    DstSubresource: 0,
                    pSrcResource: (ID3D12Resource*)source,
                    SrcSubresource: 0,
                    Format: (DXGI_FORMAT)transfer.ResolveFormat);
            }
            else if (transfer.Subresources is { } subresources)
            {
                RecordGpuTextureSubresourceCopy(
                    list: native,
                    destination: destination,
                    source: source,
                    subresources: subresources);
            }
            else
            {
                native->CopyResource(
                    pDstResource: (ID3D12Resource*)destination,
                    pSrcResource: (ID3D12Resource*)source);
            }

            TransitionHostResource(
                list: list,
                resource: destination,
                before: destinationState,
                after: common,
                subresource: destinationSubresource);

            TransitionHostResource(
                list: list,
                resource: source,
                before: sourceState,
                after: common,
                subresource: sourceSubresource);

            utility.SubmitAndWait(queue: queue);
        }

        if (transfer.BackingProof is { } afterCopy
            && !IsTextureTransferBackingCurrent(
                source: (ResourceObject*)transfer.Source,
                destination: to,
                proof: afterCopy))
        {
            Environment.FailFast(message: "[graphics] Texture copy backing changed before publication.");
        }

        if (diagnosticTransfer)
        {
            MarkDecorationDiagnosticWrite(
                queue: queue,
                resource: transfer.Destination,
                subresource: destinationSubresource);
        }
        else if (transfer.Subresources.HasValue
                 && SupportsColorSubresourceTracking(resource: ((ResourceObject*)transfer.Destination)->Description))
        {
            MarkSubmittedColorSubresources(
                queue: queue,
                write: new AttachmentWrite(
                    SegmentIndex: 0,
                    Resource: transfer.Destination,
                    FirstSubresource: destinationSubresource,
                    SubresourceCount: 1));
        }
        else
        {
            MarkGpuWrite(
                resource: transfer.Destination,
                queue: queue);
        }

        if (transfer.DecorationInput != null)
        {
            Interlocked.Increment(location: ref _dispatches);

            TraceGraphicsSuccess(
                message: $"[graphics] IRX-GFX-COMPUTE-R22: GPU COMPLETED identity copy mip "
                + $"{sourceSubresource} -> {destinationSubresource}; diagnostic={diagnosticTransfer}; "
                + "content not readback-verified.");
        }

        if (transfer.BlockCopy is { } completed)
        {
            TraceGraphicsSuccess(
                message:
                $"[graphics] IRX-BC-COPY GPU COMPLETED: format={completed.SourceFormat}->{completed.DestinationFormat}; "
                + $"subresources={sourceSubresource}->{destinationSubresource}; bytes={(ulong)completed.Rows * completed.RowBytes}; "
                + $"diagnostic={diagnosticTransfer}.");
        }

        TraceGraphicsSuccess(message: $"[graphics] Ordered {operation} completed.");
    }
}
