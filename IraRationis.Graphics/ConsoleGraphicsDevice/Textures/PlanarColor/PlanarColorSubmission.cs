// /*
//  * @file PlanarColorSubmission.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\PlanarColor\PlanarColorSubmission.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Buffers;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Diagnostics.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void ExecutePlanarColorDrawBoundary(
        nint queue,
        PlanarColorDrawBoundary boundary,
        OrderedTextureUploads? ordered = null)
    {
        using var stageTiming = BeginTiming(stage: GraphicsStage.ExecuteTexture);

        var upload = boundary.Upload;

        if (boundary.Complete)
        {
            CompletePlanarColorDraw(
                queue: queue,
                upload: upload);

            return;
        }

        if (Interlocked.CompareExchange(
                location1: ref upload.Phase,
                value: 1,
                comparand: 0)
            != 0)
        {
            Environment.FailFast(message: "[graphics] planar-color command list requires reset before resubmission.");
        }

        var lookupEnabled = upload.SrgbTexture
            ? UploadSrgbTextureStripConstants(upload: upload)
            : UploadPlanarColorConstants(upload: upload);

        if (!TryPreparePlanarColorTextures(
                queue: queue,
                textures: upload.Textures,
                lookupEnabled: lookupEnabled,
                ordered: ordered))
        {
            MarkDeferredDrawPreparationOmitted(phase: ref upload.Phase);

            return;
        }

        if (upload.SrgbTexture)
        {
            TraceGraphicsSuccess(
                message:
                $"[graphics] srgb-texture-strip PREPARED: vertexBytes={upload.VertexBytes}; transformBytes=64+64.");
        }
        else
        {
            TraceGraphicsSuccess(
                message: $"[graphics] planar-color PREPARED: vertexBytes={upload.VertexBytes}; "
                + $"transformBytes=64+64; sharedBytes={PlanarColorSharedConstantBytes}; lookupEnabled={lookupEnabled}.");
        }
    }

    private static void CompletePlanarColorDraw(
        nint queue,
        PlanarColorDrawUpload upload)
    {
        if (CompleteSkippedDeferredDraw(phase: ref upload.Phase))
        {
            return;
        }

        if (Interlocked.CompareExchange(
                location1: ref upload.Phase,
                value: 2,
                comparand: 1)
            != 1)
        {
            Environment.FailFast(message: "[graphics] planar-color completion without preparation.");
        }

        MarkGpuWrite(
            resource: upload.Target,
            queue: queue);

        Interlocked.Increment(location: ref _draws);

        TraceGraphicsSuccess(
            message: upload.SrgbTexture
                ? "[graphics] srgb-texture-strip GPU COMPLETED."
                : "[graphics] planar-color GPU COMPLETED triangle strip.");

        TraceColor(
            queue: queue,
            target: upload.Target,
            stage: upload.SrgbTexture
                ? "srgb-texture-strip-output"
                : "planar-color-output");

        PreviewCompletedTextureDraw(
            queue: queue,
            target: upload.Target);
    }

    private static bool ArePlanarColorSourcesCurrent(
        PlanarColorDrawUpload upload)
    {
        return IsResource(value: upload.Target)
            && ((ResourceObject*)upload.Target)->Generation == upload.TargetGeneration
            && IsTextureSourceCurrent(source: upload.Transform)
            && upload.Textures.All(predicate: static binding => IsTextureSourceCurrent(source: binding.Source));
    }

    private static bool UploadSrgbTextureStripConstants(
        PlanarColorDrawUpload upload)
    {
        ulong transformAddress = 0;
        ConstantDescriptor clipConstants = default;

        if (upload.Textures.Length != 1
            || !ArePlanarColorSourcesCurrent(upload: upload)
            || !TryGetTextureBuffer(
                source: upload.Transform,
                address: out transformAddress)
            || !TryReadConstantDescriptor(
                address: upload.Table + 0x40,
                minimum: TextureSecondTransformOffset + TextureTransformBytes,
                descriptor: out clipConstants))
        {
            RefuseDeferredDraw(reason: "srgb-texture-strip sources or clip-transform descriptor invalid.");
        }

        var rented = ArrayPool<byte>.Shared.Rent(minimumLength: upload.Capacity);

        try
        {
            var snapshot = rented.AsSpan(
                start: 0,
                length: upload.Capacity);

            snapshot.Clear();

            if (!TryReadGuestMemory(
                    address: transformAddress,
                    destination: snapshot[..TextureTransformBytes])
                || !TryReadGuestMemory(
                    address: clipConstants.Address + TextureSecondTransformOffset,
                    destination: snapshot.Slice(
                        start: 256,
                        length: TextureTransformBytes))
                || !TryReadGuestMemory(
                    address: upload.Vertex,
                    destination: snapshot.Slice(
                        start: PlanarColorVertexOffset,
                        length: upload.VertexBytes))
                || !TryReadMappingRecord(
                    address: upload.Table + 0x40,
                    result: out ConstantDescriptor recheck)
                || !MatchesConstantDescriptor(
                    leftDescriptor: clipConstants,
                    rightDescriptor: recheck)
                || !ArePlanarColorSourcesCurrent(upload: upload))
            {
                RefuseDeferredDraw(reason: "srgb-texture-strip submission snapshot changed or is unreadable.");
            }

            MapPlanarColorUpload(
                host: upload.Host,
                snapshot: snapshot);

            return false;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(array: rented);
        }
    }

    private static bool UploadPlanarColorConstants(
        PlanarColorDrawUpload upload)
    {
        ulong transformAddress = 0;
        ConstantDescriptor transformConstants = default;
        ConstantDescriptor sharedConstants = default;

        if (!ArePlanarColorSourcesCurrent(upload: upload)
            || !TryGetTextureBuffer(
                source: upload.Transform,
                address: out transformAddress)
            || !TryReadConstantDescriptor(
                address: upload.Table + 0xA0,
                minimum: TextureSecondTransformOffset + TextureTransformBytes,
                descriptor: out transformConstants)
            || !TryReadConstantDescriptor(
                address: upload.Table + 0xC0,
                minimum: PlanarColorSharedConstantBytes,
                descriptor: out sharedConstants))
        {
            RefuseDeferredDraw(
                reason: "planar-color sources changed or constant descriptors lack their full required extent.");
        }

        var rented = ArrayPool<byte>.Shared.Rent(minimumLength: upload.Capacity);

        try
        {
            var snapshot = rented.AsSpan(
                start: 0,
                length: upload.Capacity);

            snapshot.Clear();

            if (!TryReadGuestMemory(
                    address: transformAddress,
                    destination: snapshot[..TextureTransformBytes])
                || !TryReadGuestMemory(
                    address: transformConstants.Address + TextureSecondTransformOffset,
                    destination: snapshot.Slice(
                        start: 256,
                        length: TextureTransformBytes))
                || !TryReadGuestMemory(
                    address: sharedConstants.Address,
                    destination: snapshot.Slice(
                        start: 512,
                        length: PlanarColorSharedConstantBytes))
                || !TryReadGuestMemory(
                    address: upload.Vertex,
                    destination: snapshot.Slice(
                        start: PlanarColorVertexOffset,
                        length: upload.VertexBytes))
                || !TryReadMappingRecord(
                    address: upload.Table + 0xA0,
                    result: out ConstantDescriptor transformRecheck)
                || !TryReadMappingRecord(
                    address: upload.Table + 0xC0,
                    result: out ConstantDescriptor sharedRecheck)
                || !MatchesConstantDescriptor(
                    leftDescriptor: transformConstants,
                    rightDescriptor: transformRecheck)
                || !MatchesConstantDescriptor(
                    leftDescriptor: sharedConstants,
                    rightDescriptor: sharedRecheck)
                || !ArePlanarColorSourcesCurrent(upload: upload))
            {
                RefuseDeferredDraw(
                    reason: "planar-color submission snapshot is unreadable or its descriptors changed.");
            }

            var lookupEnabled = ReadDescriptorUInt32(
                    bytes: snapshot,
                    offset: 512 + PlanarColorLookupEnableOffset)
                != 0;

            if (lookupEnabled && upload.Textures.Length != 4)
            {
                RefuseDeferredDraw(
                    reason: "planar-color lookup is enabled but table+0x80 lacks a supported retained Texture3D SRV.");
            }

            MapPlanarColorUpload(
                host: upload.Host,
                snapshot: snapshot);

            return lookupEnabled;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(array: rented);
        }
    }

    private static void MapPlanarColorUpload(
        nint host,
        ReadOnlySpan<byte> snapshot)
    {
        var noRead = default(HostRange);

        void* mapped = null;

        CheckHostResult(
            resultCode: ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(
                value: host,
                index: 8))(
                host,
                0,
                &noRead,
                &mapped),
            operation: "map planar-color draw upload");

        if (mapped == null)
        {
            Environment.FailFast(message: "[graphics] planar-color upload mapping returned null.");
        }

        var written = new HostRange { End = (nuint)snapshot.Length };

        try
        {
            snapshot.CopyTo(
                destination: new Span<byte>(
                    pointer: mapped,
                    length: snapshot.Length));
        }
        finally
        {
            ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)Slot(
                value: host,
                index: 9))(
                host,
                0,
                &written);
        }
    }

    // Legacy consumers may have already recorded native work in a shared segment.
    // They cannot omit a producer without isolating that segment first.
    private static void PreparePlanarColorTextures(
        nint queue,
        PlanarColorTextureBinding[] textures,
        bool lookupEnabled,
        OrderedTextureUploads? ordered = null,
        bool texturesAreRead = true)
    {
        if (!TryPreparePlanarColorTextures(
                queue: queue,
                textures: textures,
                lookupEnabled: lookupEnabled,
                ordered: ordered,
                texturesAreRead: texturesAreRead))
        {
            Environment.FailFast(
                message: "[graphics] Sampled texture unavailable for a non-isolated graphics consumer.");
        }
    }

    private static bool TryPreparePlanarColorTextures(
        nint queue,
        PlanarColorTextureBinding[] textures,
        bool lookupEnabled,
        OrderedTextureUploads? ordered = null,
        bool texturesAreRead = true)
    {
        uint uploadedMask = 0;

        for (var textureIndex = 0; textureIndex < textures.Length; textureIndex++)
        {
            var binding = textures[textureIndex];

            var readiness = GetSampledTextureReadiness(
                binding: binding,
                queue: queue);

            if (readiness == SampledTextureReadiness.Invalid)
            {
                ReportTextureBackingFailure(
                    queue: queue,
                    textures: textures);

                Environment.FailFast(message: $"[graphics] sampled texture {textureIndex} refused: {readiness}.");
            }

            if (readiness == SampledTextureReadiness.ForeignQueue)
            {
                ReportTextureBackingFailure(
                    queue: queue,
                    textures: textures);

                var foreignQueueReason
                    = $"sampled texture {textureIndex} refused: {readiness}; descriptor={binding.Source.Token}";

                if (TryOmitUnavailableProducer(
                        family: "SampledTexture",
                        reason: foreignQueueReason))
                {
                    return false;
                }

                Environment.FailFast(message: $"[graphics] {foreignQueueReason}");
            }

            if (!texturesAreRead || (textureIndex == 3 && !lookupEnabled))
            {
                continue;
            }

            if (readiness == SampledTextureReadiness.Ready)
            {
                continue;
            }

            var resource = (ResourceObject*)binding.Source.Resource;
            var gpuWritable = (resource->Description.Flags & TextureGpuWriteFlags) != 0;

            var sourceFailure = readiness != SampledTextureReadiness.Missing
                ? $"not attempted: {readiness}"
                : binding.DepthPlaneSubresource.HasValue
                    ? "not attempted: depth/stencil producer required"
                    : textureIndex == 3
                        ? "not attempted: dedicated lookup producer required"
                        : gpuWritable
                            ? "not attempted: GPU-writable resource requires authoritative producer"
                            : "CPU snapshot not admitted";

            // Only a wholly CPU-owned texture is eligible for upload. A missing or partial GPU
            // producer cannot be repaired by reading potentially stale console pages.
            if (readiness == SampledTextureReadiness.Missing
                && !binding.DepthPlaneSubresource.HasValue
                && textureIndex != 3
                && !gpuWritable
                && (HasUploadedSampledView(
                        textures: textures,
                        index: textureIndex,
                        uploadedMask: uploadedMask)
                    || UploadSampledTextureView(
                        queue: queue,
                        binding: binding,
                        failure: out sourceFailure,
                        ordered: ordered)))
            {
                uploadedMask |= 1U << textureIndex;

                continue;
            }

            ReportTextureBackingFailure(
                queue: queue,
                textures: textures);

            var reason = $"sampled texture {textureIndex} refused: {readiness}; "
                + $"descriptor={binding.Source.Token}; generation={binding.Source.Generation}; "
                + $"flags=0x{resource->Description.Flags:X}; CPU upload failure={sourceFailure}.";

            if (TryOmitUnavailableProducer(
                    family: "SampledTexture",
                    reason: reason))
            {
                return false;
            }

            Environment.FailFast(message: $"[graphics] {reason}");
        }

        return true;
    }
}
