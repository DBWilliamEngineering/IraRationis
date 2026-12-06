// /*
//  * @file IndexedUiStaging.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\IndexedUiStaging.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Buffers;
using System.Buffers.Binary;
using IraRationis.Graphics.Diagnostics;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Raster;
using IraRationis.Shaders.Raster.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private const int IndexedUiStackSnapshotLimit = 1024;

    private static int _compactIndexedUiUploads;

    private static readonly bool EnableUnoccludedIndexedUiProbe =
        Environment.GetEnvironmentVariable(variable: "IRX_PROBE_INDEXED_UI_UNOCCLUDED") == "1";

    private static long _unoccludedIndexedUiPreparations;

    private static long _unoccludedIndexedUiCompletions;

    private static int _unoccludedIndexedUiProbeDisabledReported;

    private static void StageIndexedUiUpload(
        IndexedUiUpload upload)
    {
        var plan = upload.Plan;

        var tryCompact =
            EnableCompactIndexedUpload && !EnableColorFlow && plan.IndexBytes is > 0 and <= MaximumCompactIndexBytes;

        var checkedIndices = tryCompact
            ? stackalloc byte[plan.IndexBytes]
            : [];

        var offset = 0;
        var bytes = 0;

        if (tryCompact)
        {
            ReadIndexedUiIndexRange(
                upload: upload,
                indices: checkedIndices,
                offset: out offset,
                bytes: out bytes);

            if (TryStageCompactIndexedUiUpload(
                    upload: upload,
                    indices: checkedIndices,
                    offset: offset,
                    bytes: bytes))
            {
                return;
            }
        }

        var rented = ArrayPool<byte>.Shared.Rent(minimumLength: plan.Capacity);

        try
        {
            var snapshot = rented.AsSpan(
                start: 0,
                length: plan.Capacity);

            snapshot.Clear();

            var indices = snapshot.Slice(
                start: plan.IndexOffset,
                length: plan.IndexBytes);

            if (tryCompact)
            {
                checkedIndices.CopyTo(destination: indices);
            }
            else
            {
                ReadIndexedUiIndexRange(
                    upload: upload,
                    indices: indices,
                    offset: out offset,
                    bytes: out bytes);
            }

            var vertices = snapshot.Slice(
                start: upload.VertexOffset + offset,
                length: bytes);

            ReadIndexedUiVertexData(
                upload: upload,
                indices: indices,
                vertices: vertices,
                offset: offset,
                constants: snapshot);

            MapPlanarColorUpload(
                host: upload.Host,
                snapshot: snapshot);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(array: rented);
        }
    }

    private static bool TryStageCompactIndexedUiUpload(
        IndexedUiUpload upload,
        ReadOnlySpan<byte> indices,
        int offset,
        int bytes)
    {
        var plan = upload.Plan;
        var stagingBytes = upload.VertexOffset + bytes;

        if (bytes > MaximumCompactVertexBytes || stagingBytes + indices.Length > plan.Capacity / 2)
        {
            return false;
        }

        var rented = stagingBytes > IndexedUiStackSnapshotLimit
            ? ArrayPool<byte>.Shared.Rent(minimumLength: stagingBytes)
            : null;

        try
        {
            var staging = rented == null
                ? stackalloc byte[stagingBytes]
                : rented.AsSpan(
                    start: 0,
                    length: stagingBytes);

            var constants = staging[..upload.VertexOffset];
            var vertices = staging[upload.VertexOffset..];

            constants.Clear();

            ReadIndexedUiVertexData(
                upload: upload,
                indices: indices,
                vertices: vertices,
                offset: offset,
                constants: constants);

            WriteCompactIndexedUpload(
                host: upload.Host,
                hostOffset: 0,
                capacity: plan.Capacity,
                constantDestination: 0,
                vertexDestination: upload.VertexOffset + offset,
                indexDestination: plan.IndexOffset,
                constants: constants,
                vertices: vertices,
                indices: indices);
        }
        finally
        {
            if (rented != null)
            {
                ArrayPool<byte>.Shared.Return(
                    array: rented,
                    clearArray: true);
            }
        }

        var observations = Interlocked.Increment(location: ref _compactIndexedUiUploads);

        if (GraphicsLogSampling.IsSample(count: observations))
        {
            Console.Error.WriteLine(
                value: $"[performance] Indexed UI compact upload: observations={observations}; "
                + $"variant={upload.Variant}; vertexOffset={offset}; vertexBytes={bytes}; indexBytes={indices.Length}; "
                + $"copiedBytes={stagingBytes + indices.Length}; allocationBytes={plan.Capacity}.");
        }

        return true;
    }

    private static void ReadIndexedUiIndexRange(
        IndexedUiUpload upload,
        Span<byte> indices,
        out int offset,
        out int bytes)
    {
        if (!TryReadGuestMemory(
                address: upload.Plan.IndexAddress,
                destination: indices))
        {
            RefuseDeferredDraw(reason: "indexed-ui index snapshot refused.");
        }

        if (!TryGetVertexRange(
                plan: upload.Plan,
                indices: indices,
                byteOffset: out offset,
                byteCount: out bytes))
        {
            RefuseDeferredDraw(reason: "indexed-ui snapshot contains an index outside its vertex view.");
        }
    }

    private static void ReadIndexedUiVertexData(
        IndexedUiUpload upload,
        ReadOnlySpan<byte> indices,
        Span<byte> vertices,
        int offset,
        Span<byte> constants)
    {
        var pixelConstantBytes = IndexedUiCompiler.PixelConstantBytes(variant: upload.Variant);
        var batchBytes = IndexedUiCompiler.BatchConstantBytes(variant: upload.Variant);

        if (!TryReadGuestMemory(
                address: upload.Vertex + (ulong)offset,
                destination: vertices)
            || !TryReadGuestMemory(
                address: upload.VertexConstants.Address,
                destination: constants[..upload.VertexConstantBytes])
            || (pixelConstantBytes != 0
                && !TryReadGuestMemory(
                    address: upload.PixelConstants.Address,
                    destination: constants.Slice(
                        start: upload.PixelConstantOffset,
                        length: pixelConstantBytes))))
        {
            RefuseDeferredDraw(reason: "indexed-ui vertex or constant snapshot refused.");
        }

        if (batchBytes != 0
            && !AreIndexedUiBatchesPresent(
                plan: upload.Plan,
                indices: indices,
                referencedVertices: vertices,
                firstVertexByte: offset,
                constantBytes: upload.VertexConstantBytes,
                batchBytes: batchBytes))
        {
            RefuseDeferredDraw(reason: $"Indexed UI {upload.Variant} vertex selected constants outside its CBV.");
        }

        if (upload.Variant == IndexedUiVariant.BatchedDualTexture)
        {
            var pixelConstants = constants.Slice(
                start: upload.PixelConstantOffset,
                length: pixelConstantBytes);

            upload.Coverage = IndexedUiCoverageParameters.Read(constants: pixelConstants);
            upload.UnoccludedOriginalCoverage = null;

            // Diagnostic only. The verified pixel shader's identity-opacity branch
            // does not read either texture. Modify only the owned host CBV snapshot,
            // never guest memory or the missing producer's resource contents.
            if (upload.Coverage.RequiresTextures && IsUnresolvedIndexedUiProducerPair(upload: upload))
            {
                if (EnableUnoccludedIndexedUiProbe)
                {
                    upload.UnoccludedOriginalCoverage = upload.Coverage;

                    BinaryPrimitives.WriteSingleLittleEndian(
                        destination: pixelConstants[sizeof(float)..],
                        value: IndexedUiCoverageParameters.IdentityOpacity);

                    upload.Coverage = IndexedUiCoverageParameters.Read(constants: pixelConstants);

                    if (upload.Coverage.RequiresTextures)
                    {
                        Environment.FailFast(
                            message: "[graphics] Unoccluded Indexed UI probe failed to disable texture reads.");
                    }
                }
                else if (Interlocked.Exchange(
                             location1: ref _unoccludedIndexedUiProbeDisabledReported,
                             value: 1)
                         == 0)
                {
                    Console.Error.WriteLine(
                        value: "[graphics] Unoccluded Indexed UI probe is disabled; "
                        + "set IRX_PROBE_INDEXED_UI_UNOCCLUDED=1 for diagnostic-only continuation.");
                }
            }
        }

        if (IndexedUiSourceTraceEnabled)
        {
            TraceIndexedUiGlyphCoverage(
                upload: upload,
                indices: indices,
                vertices: vertices,
                vertexOffset: offset,
                constants: constants);
        }
    }
}
