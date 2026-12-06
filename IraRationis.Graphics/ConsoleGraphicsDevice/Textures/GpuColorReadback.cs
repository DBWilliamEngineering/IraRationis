// SPDX-License-Identifier: GPL-3.0-or-later
// Ordered, exact typed color readback. Never interpret a missing producer as zero data.

using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static bool TryRecordGpuColorReadback(nint self, nint destination, uint x, uint y, uint z,
        nint source, nint box)
    {
        if (_host == null || Host(self) == 0 || *(uint*)(self + 0x10) != 0 || x != 0 || y != 0 || z != 0 ||
            !TryReadLinearCopyLocation(source, out var from) || from.Kind != 0 || from.SubresourceIndex != 0 ||
            !TryReadLinearCopyLocation(destination, out var to) || to.Kind != 1 || from.Resource == to.Resource ||
            !IsResource(from.Resource) || !IsResource(to.Resource))
        {
            return false;
        }

        var input = (ResourceObject*)from.Resource;
        var output = (ResourceObject*)to.Resource;
        var shape = input->Description;

        if (shape.Dimension != 3 || shape.MipLevels != 1 || shape.DepthOrArraySize != 1 || shape.SampleCount != 1 ||
            shape.SampleQuality != 0 || shape.Width is 0 or > MaximumLinearCopyExtent ||
            shape.Height is 0 or > MaximumLinearCopyExtent || (shape.Flags & 2U) != 0 || (shape.Flags & 5U) == 0 ||
            shape.Format != to.Format || HostTextureViewFormats.BackingFormat(shape) != to.Format ||
            !TryLinearPixelBytes(to.Format, out var pixelBytes) || to.Width != shape.Width ||
            to.Height != shape.Height || to.Depth != 1 || (to.Offset & 511) != 0 || (to.Pitch & 255) != 0 ||
            (box != 0 && (!TryReadLinearCopyBox(box, out var region) || region.Left != 0 || region.Top != 0 ||
                          region.Front != 0 || region.Right != to.Width || region.Bottom != to.Height || region.Back != 1)))
        {
            return false;
        }

        var rowBytes = to.Width * pixelBytes;
        var bytes = (ulong)(to.Height - 1) * to.Pitch + rowBytes;

        if (to.Pitch < rowBytes || bytes == 0 || bytes > MaximumLinearCopyBytes ||
            !IsOwnedReadbackTarget(output, to.Offset, bytes) ||
            !ResourceFootprint(input->Description, out var sourceFootprint) ||
            !AreDisjointGuestLinearRanges(input->Address, sourceFootprint.Size, output->Address, output->Description.Width) ||
            !TryProveTextureTransferBacking(input, output, out var proof, out _, allowPrivateDestination: true) ||
            proof?.DestinationKind == ReservedTransferBacking)
        {
            return false;
        }

        var state = StateFor(self);

        if (state.MemoryBoundaries.Count >= MaximumMemoryOperations)
        {
            return false;
        }

        state.RetainObject(from.Resource);
        state.RetainObject(to.Resource);
        var operation = new GpuColorReadback(from.Resource, input->Generation, to.Resource, output->Generation,
            output->Address, to.Offset, to.Width, to.Height, to.Format, rowBytes, to.Pitch, bytes, proof);
        SealMemoryBoundary(self, state, null, null, new DeferredCopy(0, 0, 0, ColorReadback: operation));

        return true;
    }

    private static bool IsOwnedReadbackTarget(ResourceObject* output, ulong offset, ulong bytes)
    {
        return output->Description.Dimension == 1 && output->Description.Layout == 1 &&
               output->Description.Flags == 0 && output->OwnedMemory != 0 && output->OwningHeap == 0 &&
               output->FreeHook == 0 && output->Address == (nuint)output->OwnedMemory &&
               output->HostResource == 0 && Volatile.Read(ref output->HostWriterQueue) == 0 &&
               offset <= output->Description.Width && bytes <= output->Description.Width - offset &&
               offset <= ulong.MaxValue - output->Address && bytes <= ulong.MaxValue - output->Address - offset &&
               DescriptorRange(output->Address + offset, bytes, true);
    }

    private static bool IsColorReadbackCurrent(GpuColorReadback operation)
    {
        if (!IsResource(operation.Source) || !IsResource(operation.Destination))
        {
            return false;
        }

        var input = (ResourceObject*)operation.Source;
        var output = (ResourceObject*)operation.Destination;

        return input->Generation == operation.SourceGeneration && output->Generation == operation.DestinationGeneration &&
               output->Address == operation.DestinationAddress &&
               IsOwnedReadbackTarget(output, operation.DestinationOffset, operation.Bytes) &&
               (operation.Backing is { } proof ? IsTextureTransferBackingCurrent(input, output, proof) :
                   HasOwnedTextureBacking(input) && HasOwnedTextureBacking(output)) &&
               ResourceFootprint(input->Description, out var footprint) &&
               AreDisjointGuestLinearRanges(input->Address, footprint.Size, output->Address, output->Description.Width);
    }

    private static void ExecuteGpuColorReadback(nint queue, GpuColorReadback operation)
    {
        if (queue == 0 || !IsColorReadbackCurrent(operation))
        {
            Environment.FailFast("[graphics] Color readback retained allocation changed.");
        }

        var input = (ResourceObject*)operation.Source;
        var host = input->HostResource;

        if (host == 0 || !TryReadDecorationProducer(operation.Source, 0, queue, out var diagnostic) || diagnostic)
        {
            RefuseUnavailableProducer("ColorReadback", "complete same-queue color producer missing");

            return;
        }

        var address = operation.DestinationAddress + operation.DestinationOffset;

        lock (GpuWritableBackingGate)
        {
            if (_gpuWritableBackingHistoryIncomplete || HasGpuWritableBackingOverlap(address, operation.Bytes))
            {
                RefuseUnavailableProducer("ColorReadback", "destination CPU authority not established");

                return;
            }
        }

        var footprint = GetBlockRegionFootprint(host, operation.Width, operation.Height, operation.Height,
            operation.RowBytes, out var required);

        if ((uint)footprint.Footprint.Format != operation.Format)
        {
            Environment.FailFast("[graphics] Color readback footprint format differs.");
        }

        using var utility = AcquireUtilityContext(0, 0);
        nint readback = 0;
        void* mapped = null;

        try
        {
            CheckHostResult(CreateHostResource(HostBufferDescription(required), (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK,
                CopyDestination, &readback), "color readback buffer");
            RequireHostObject(readback, "color readback buffer");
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
            TransitionHostResource(utility.List, host, 0, CopySource, 0);
            ((ID3D12GraphicsCommandList*)utility.List)->CopyTextureRegion(&to, 0, 0, 0, &from, null);
            TransitionHostResource(utility.List, host, CopySource, 0, 0);
            utility.SubmitAndWait(queue);
            CheckHostResult(_host->GetDeviceRemovedReason(), "color readback device status");

            var range = new HostRange { End = (nuint)required };
            CheckHostResult(((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(readback, HostMapResourceSlot))
                (readback, 0, &range, &mapped), "color readback map");

            if (mapped == null)
            {
                Environment.FailFast("[graphics] Color readback map returned null.");
            }

            // Copy only meaningful row bytes, leaving destination row padding untouched.
            // Owned target allocation remains retained; no raw writes to borrowed memory.
            lock (HostResourceGate)
            {
                lock (GpuWritableBackingGate)
                {
                    if (!IsColorReadbackCurrent(operation) || input->HostResource != host ||
                        !TryReadDecorationProducer(operation.Source, 0, queue, out var currentDiagnostic) || currentDiagnostic ||
                        _gpuWritableBackingHistoryIncomplete || HasGpuWritableBackingOverlap(address, operation.Bytes))
                    {
                        Environment.FailFast("[graphics] Color readback authority changed before publication.");
                    }

                    for (var row = 0U; row < operation.Height; row++)
                    {
                        nuint written = 0;
                        if (WriteProcessMemory(-1, (void*)(nuint)(address + (ulong)row * operation.Pitch),
                                (byte*)mapped + (nuint)((ulong)row * footprint.Footprint.RowPitch),
                                operation.RowBytes, &written) == 0 || written != operation.RowBytes)
                        {
                            Environment.FailFast("[graphics] Color readback destination publication failed.");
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
                ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)Slot(readback, HostUnmapResourceSlot))
                    (readback, 0, &noWrites);
            }

            ReleaseHostObject(readback);
        }

        TraceGraphicsSuccess($"[graphics] IRX-COLOR-READBACK completed: {operation.Width}x{operation.Height}; format={operation.Format}.");
    }
}
