// SPDX-License-Identifier: GPL-3.0-or-later
// Explicit copy population only. Allocation flags never establish initialized contents.

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static bool CheckWholeColorTransfer(nint value, nint queue, bool requireProducer)
    {
        if (queue == 0 || !IsResource(value))
        {
            return false;
        }

        var resource = (ResourceObject*)value;
        var description = resource->Description;
        if (!IsGpuCopyColorSurface(description))
        {
            return false;
        }

        // The ledger lock is reentrant. Keep one consistent subresource snapshot
        // while checking the selected whole allocation; never wait for the GPU here.
        lock (TextureSubresourceWriterGate)
        {
            var count = (uint)description.MipLevels * description.DepthOrArraySize;
            for (var subresource = 0U; subresource < count; subresource++)
            {
                if (!CheckDecorationContent(value, subresource, queue, requireProducer, out var diagnostic) || diagnostic)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsCpuOriginTextureCopyShape(in ResourceDescription source, in ResourceDescription destination)
    {
        // The upload plan describes the source's guest layout and the host's
        // logical texel layout. Require exact typed format and shape; do not
        // reinterpret compressed, depth, MSAA, or typeless data here.
        return (source.Flags & TextureGpuWriteFlags) == 0 &&
               Texture2DGeometry.TryGetExtent(source, 0, out _, out _) &&
               IsGpuCopyColorSurface(destination) && source.Width == destination.Width &&
               source.Height == destination.Height && source.MipLevels == destination.MipLevels &&
               source.DepthOrArraySize == destination.DepthOrArraySize && source.Format == destination.Format &&
               HostTextureViewFormats.BackingFormat(source) == HostTextureViewFormats.BackingFormat(destination) &&
               HostTextureViewFormats.TryGetColorCopyFormat(source.Format, out _) &&
               TryLinearPixelBytes(source.Format, out _);
    }

    private static bool HasCpuOriginTextureAuthority(ResourceObject* source)
    {
        lock (TextureSubresourceWriterGate)
        {
            var key = ((nint)source, source->Generation);
            return Volatile.Read(ref source->HostWriterQueue) == 0 &&
                   !ColorSubresourceWriters.ContainsKey(key) && !PendingRegionImages.ContainsKey(key) &&
                   !DecorationDiagnosticWriters.ContainsKey(key) && !CompletedDepthPlanes.ContainsKey(key) &&
                   !CompletedStencilPlanes.ContainsKey(key);
        }
    }

    private static bool TryRecordCpuOriginTextureCopy(nint self, ResourceObject* destination, ResourceObject* source)
    {
        if (!IsCpuOriginTextureCopyShape(source->Description, destination->Description) ||
            !HasCpuOriginTextureAuthority(source) ||
            !TryPlanTextureTexture(source->Description, out var plan) || plan == null ||
            !TryProveTextureTransferBacking(source, destination, out var proof, out _, true) ||
            proof?.DestinationKind == ReservedTransferBacking)
        {
            return false;
        }

        return TryRecordGpuTextureTransfer(self, destination, source, backingProof: proof, cpuOrigin: true);
    }

    private static void ExecuteCpuOriginTextureCopy(nint queue, GpuTextureTransfer transfer)
    {
        var source = (ResourceObject*)transfer.Source;
        var destination = (ResourceObject*)transfer.Destination;
        if (!IsCpuOriginTextureCopyShape(source->Description, destination->Description) ||
            !HasCpuOriginTextureAuthority(source) || !CheckWholeColorTransfer(transfer.Destination, queue, false) ||
            !ResourceFootprint(destination->Description, out var footprint) ||
            (transfer.BackingProof is null &&
             (!HasOwnedTextureBacking(source) || !HasOwnedTextureBacking(destination))))
        {
            RefuseUnavailableProducer("CpuOriginTextureCopy", "source or destination authority not established");

            return;
        }

        CheckHostResult(MaterializeHostResource(transfer.Destination, out var host), "CPU-origin texture destination");
        RequireHostObject(host, "CPU-origin texture destination");
        ReserveGpuWritableBacking(destination, footprint.Size, true);
        if (transfer.BackingProof is { } before && !IsTextureTransferBackingCurrent(source, destination, before))
        {
            Environment.FailFast("[graphics] CPU-origin copy physical mapping changed before upload.");
        }

        // Stage from the explicit source into the destination directly. Do not
        // mark the CPU source as a GPU producer or populate arbitrary sampled targets.
        if (!UploadTextureTexture(queue, transfer.Source, host, out var failure,
                expectedBacking: transfer.BackingProof?.SourceRuns ?? default, requireBackingIdentity: true))
        {
            RefuseUnavailableProducer("CpuOriginTextureCopy", failure);

            return;
        }

        CheckHostResult(_host->GetDeviceRemovedReason(), "CPU-origin texture upload device status");
        if (!HasCpuOriginTextureAuthority(source) || destination->HostResource != host ||
            (transfer.BackingProof is { } after && !IsTextureTransferBackingCurrent(source, destination, after)))
        {
            Environment.FailFast("[graphics] CPU-origin copy authority changed before publication.");
        }

        MarkGpuWrite(transfer.Destination, queue);
        TraceGraphicsSuccess($"[graphics] IRX-TEXTURE-CPU-COPY completed: source={transfer.SourceGeneration}; " +
                             $"destination={transfer.DestinationGeneration}; mips={destination->Description.MipLevels}; " +
                             $"slices={destination->Description.DepthOrArraySize}.");
    }
}
