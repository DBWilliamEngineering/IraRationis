// /*
//  * @file GpuColorReadback.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\GpuColorReadback.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static bool TryRecordGpuColorReadback(
        nint self,
        nint destination,
        uint x,
        uint y,
        uint z,
        nint source,
        nint box)
    {
        if (_host == null
            || Host(value: self) == 0
            || *(uint*)(self + 0x10) != 0
            || x != 0
            || y != 0
            || z != 0
            || !TryReadLinearCopyLocation(
                address: source,
                location: out var from)
            || from.Kind != 0
            || from.SubresourceIndex != 0
            || !TryReadLinearCopyLocation(
                address: destination,
                location: out var to)
            || to.Kind != 1
            || from.Resource == to.Resource
            || !IsResource(value: from.Resource)
            || !IsResource(value: to.Resource))
        {
            return false;
        }

        var input = (ResourceObject*)from.Resource;
        var output = (ResourceObject*)to.Resource;
        var shape = input->Description;

        if (shape.Dimension != 3
            || shape.MipLevels != 1
            || shape.DepthOrArraySize != 1
            || shape.SampleCount != 1
            || shape.SampleQuality != 0
            || shape.Width is 0 or > MaximumLinearCopyExtent
            || shape.Height is 0 or > MaximumLinearCopyExtent
            || (shape.Flags & 2U) != 0
            || (shape.Flags & 5U) == 0
            || shape.Format != to.Format
            || HostTextureViewFormats.BackingFormat(guest: shape) != to.Format
            || !TryLinearPixelBytes(
                format: to.Format,
                bytes: out var pixelBytes)
            || to.Width != shape.Width
            || to.Height != shape.Height
            || to.Depth != 1
            || (to.Offset & 511) != 0
            || (to.Pitch & 255) != 0
            || (box != 0
                && (!TryReadLinearCopyBox(
                        address: box,
                        box: out var region)
                    || region.Left != 0
                    || region.Top != 0
                    || region.Front != 0
                    || region.Right != to.Width
                    || region.Bottom != to.Height
                    || region.Back != 1)))
        {
            return false;
        }

        var rowBytes = to.Width * pixelBytes;
        var bytes = (ulong)(to.Height - 1) * to.Pitch + rowBytes;

        if (to.Pitch < rowBytes
            || bytes == 0
            || bytes > MaximumLinearCopyBytes
            || !IsOwnedReadbackTarget(
                output: output,
                offset: to.Offset,
                bytes: bytes)
            || !ResourceFootprint(
                description: input->Description,
                info: out var sourceFootprint)
            || !AreDisjointGuestLinearRanges(
                first: input->Address,
                firstBytes: sourceFootprint.Size,
                second: output->Address,
                secondBytes: output->Description.Width)
            || !TryProveTextureTransferBacking(
                source: input,
                destination: output,
                proof: out var proof,
                reason: out var _,
                allowPrivateDestination: true)
            || proof?.DestinationKind == ReservedTransferBacking)
        {
            return false;
        }

        var state = StateFor(self: self);

        if (state.MemoryBoundaries.Count >= MaximumMemoryOperations)
        {
            return false;
        }

        state.RetainObject(value: from.Resource);
        state.RetainObject(value: to.Resource);

        var operation = new GpuColorReadback(
            Source: from.Resource,
            SourceGeneration: input->Generation,
            Destination: to.Resource,
            DestinationGeneration: output->Generation,
            DestinationAddress: output->Address,
            DestinationOffset: to.Offset,
            Width: to.Width,
            Height: to.Height,
            Format: to.Format,
            RowBytes: rowBytes,
            Pitch: to.Pitch,
            Bytes: bytes,
            Backing: proof);

        SealMemoryBoundary(
            self: self,
            state: state,
            write: null,
            wait: null,
            copy: new DeferredCopy(
                Destination: 0,
                Source: 0,
                Size: 0,
                ColorReadback: operation));

        return true;
    }

    private static bool IsOwnedReadbackTarget(
        ResourceObject* output,
        ulong offset,
        ulong bytes)
    {
        return output->Description.Dimension == 1
            && output->Description.Layout == 1
            && output->Description.Flags == 0
            && output->OwnedMemory != 0
            && output->OwningHeap == 0
            && output->FreeHook == 0
            && output->Address == (nuint)output->OwnedMemory
            && output->HostResource == 0
            && Volatile.Read(location: ref output->HostWriterQueue) == 0
            && offset <= output->Description.Width
            && bytes <= output->Description.Width - offset
            && offset <= ulong.MaxValue - output->Address
            && bytes <= ulong.MaxValue - output->Address - offset
            && DescriptorRange(
                address: output->Address + offset,
                size: bytes,
                writable: true);
    }

    private static bool IsColorReadbackCurrent(
        GpuColorReadback operation)
    {
        if (!IsResource(value: operation.Source) || !IsResource(value: operation.Destination))
        {
            return false;
        }

        var input = (ResourceObject*)operation.Source;
        var output = (ResourceObject*)operation.Destination;

        return input->Generation == operation.SourceGeneration
            && output->Generation == operation.DestinationGeneration
            && output->Address == operation.DestinationAddress
            && IsOwnedReadbackTarget(
                output: output,
                offset: operation.DestinationOffset,
                bytes: operation.Bytes)
            && (operation.Backing is { } proof
                ? IsTextureTransferBackingCurrent(
                    source: input,
                    destination: output,
                    proof: proof)
                : HasOwnedTextureBacking(resource: input) && HasOwnedTextureBacking(resource: output))
            && ResourceFootprint(
                description: input->Description,
                info: out var footprint)
            && AreDisjointGuestLinearRanges(
                first: input->Address,
                firstBytes: footprint.Size,
                second: output->Address,
                secondBytes: output->Description.Width);
    }

    private static void ExecuteGpuColorReadback(
        nint queue,
        GpuColorReadback operation)
    {
        if (queue == 0 || !IsColorReadbackCurrent(operation: operation))
        {
            Environment.FailFast(message: "[graphics] Color readback retained allocation changed.");
        }

        var input = (ResourceObject*)operation.Source;
        var host = input->HostResource;

        if (host == 0
            || !TryReadDecorationProducer(
                resource: operation.Source,
                subresource: 0,
                queue: queue,
                diagnostic: out var diagnostic)
            || diagnostic)
        {
            RefuseUnavailableProducer(
                family: "ColorReadback",
                reason: "complete same-queue color producer missing");

            return;
        }

        var address = operation.DestinationAddress + operation.DestinationOffset;

        lock (GpuWritableBackingGate)
        {
            if (_gpuWritableBackingHistoryIncomplete
                || HasGpuWritableBackingOverlap(
                    address: address,
                    bytes: operation.Bytes))
            {
                RefuseUnavailableProducer(
                    family: "ColorReadback",
                    reason: "destination CPU authority not established");

                return;
            }
        }

        var footprint = GetBlockRegionFootprint(
            texture: host,
            width: operation.Width,
            height: operation.Height,
            rows: operation.Height,
            rowBytes: operation.RowBytes,
            total: out var required);

        if ((uint)footprint.Footprint.Format != operation.Format)
        {
            Environment.FailFast(message: "[graphics] Color readback footprint format differs.");
        }

        using var utility = AcquireUtilityContext(
            uploadBytes: 0,
            descriptorCount: 0);

        nint readback = 0;
        void* mapped = null;

        try
        {
            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: required),
                    heapKind: (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK,
                    state: CopyDestination,
                    output: &readback),
                operation: "color readback buffer");

            RequireHostObject(
                value: readback,
                name: "color readback buffer");

            var from = new D3D12_TEXTURE_COPY_LOCATION
            {
                pResource = (ID3D12Resource*)host,
                Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX,
                SubresourceIndex = 0
            };

            var to = new D3D12_TEXTURE_COPY_LOCATION
            {
                pResource = (ID3D12Resource*)readback,
                Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT,
                PlacedFootprint = footprint
            };

            TransitionHostResource(
                list: utility.List,
                resource: host,
                before: 0,
                after: CopySource,
                subresource: 0);

            ((ID3D12GraphicsCommandList*)utility.List)->CopyTextureRegion(
                pDst: &to,
                DstX: 0,
                DstY: 0,
                DstZ: 0,
                pSrc: &from,
                pSrcBox: null);

            TransitionHostResource(
                list: utility.List,
                resource: host,
                before: CopySource,
                after: 0,
                subresource: 0);

            utility.SubmitAndWait(queue: queue);

            CheckHostResult(
                resultCode: _host->GetDeviceRemovedReason(),
                operation: "color readback device status");

            var range = new HostRange { End = (nuint)required };

            CheckHostResult(
                resultCode: ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(
                    value: readback,
                    index: HostMapResourceSlot))(
                    readback,
                    0,
                    &range,
                    &mapped),
                operation: "color readback map");

            if (mapped == null)
            {
                Environment.FailFast(message: "[graphics] Color readback map returned null.");
            }

            // Copy only meaningful row bytes, leaving destination row padding untouched.
            // Owned target allocation remains retained; no raw writes to borrowed memory.
            lock (HostResourceGate)
            {
                lock (GpuWritableBackingGate)
                {
                    if (!IsColorReadbackCurrent(operation: operation)
                        || input->HostResource != host
                        || !TryReadDecorationProducer(
                            resource: operation.Source,
                            subresource: 0,
                            queue: queue,
                            diagnostic: out var currentDiagnostic)
                        || currentDiagnostic
                        || _gpuWritableBackingHistoryIncomplete
                        || HasGpuWritableBackingOverlap(
                            address: address,
                            bytes: operation.Bytes))
                    {
                        Environment.FailFast(
                            message: "[graphics] Color readback authority changed before publication.");
                    }

                    for (var row = 0U; row < operation.Height; row++)
                    {
                        nuint written = 0;

                        if (WriteProcessMemory(
                                process: -1,
                                address: (void*)(nuint)(address + (ulong)row * operation.Pitch),
                                buffer: (byte*)mapped + (nuint)((ulong)row * footprint.Footprint.RowPitch),
                                size: operation.RowBytes,
                                transferred: &written)
                            == 0
                            || written != operation.RowBytes)
                        {
                            Environment.FailFast(message: "[graphics] Color readback destination publication failed.");
                        }
                    }
                }
            }
        }
        finally
        {
            if (mapped != null)
            {
                var noWrites = default(HostRange);

                ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)Slot(
                    value: readback,
                    index: HostUnmapResourceSlot))(
                    readback,
                    0,
                    &noWrites);
            }

            ReleaseHostObject(value: readback);
        }

        TraceGraphicsSuccess(
            message:
            $"[graphics] IRX-COLOR-READBACK completed: {operation.Width}x{operation.Height}; format={operation.Format}.");
    }
}
