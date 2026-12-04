/*
 * @file MeshStencilExecutionProbe.cs
 * @description Verifies mesh geometry coverage, masked stencil writes, and depth preservation.
 * @author Damon William
 * @date 2026-11-29
 */

using System.Buffers.Binary;
using System.Numerics;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Shaders.Mesh;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int MeshStencilProbeExtent = 8;
    private const int MeshStencilProbeGroups = 1;
    private const int MeshStencilProbeGeometryBytes = 38;
    private const int MeshStencilProbeVertexCount = 3;
    private const int MeshStencilProbeUvStride = sizeof(float) * 2;
    private const int MeshStencilProbeDepthPlane = 0;
    private const int MeshStencilProbeStencilPlane = 1;
    private const int MeshStencilProbePlaneCount = 2;
    private const byte MeshStencilProbeInitialStencil = 0xA5;
    private const byte MeshStencilProbeMaskOne = 0x01;
    private const byte MeshStencilProbeMaskTwo = 0x02;
    private const float MeshStencilProbeDepth = 0.625f;
    private const float MeshStencilProbeDepthTolerance = 0.000001f;
    private const float MeshStencilProbeOrigin = 1.0f;
    private const float MeshStencilProbeRight = 7.0f;
    private const float MeshStencilProbeBottom = 7.5f;

    private static void VerifyMeshSubmissionRanges()
    {
        var retained = new MeshStencilUploadLayout(38, 24);
        var stream = new MeshVertexStream(12, 2, 8, 128, 8);
        const ulong root = 0x10000;

        if (!retained.CanFitGeometry(36) || !retained.CanFitGeometry(48) || retained.CanFitGeometry(49) ||
            retained.CanFitGeometry(0) || !retained.CanFitUv(16) || retained.CanFitUv(25) ||
            !MeshStencilUploadLayout.TryGetUvLength(stream, 1, root, MeshInputLimit, out var shorter) || shorter != 16
            ||
            !MeshStencilUploadLayout.TryGetUvLength(stream, 2, root, MeshInputLimit, out var exact) || exact != 24 ||
            !MeshStencilUploadLayout.TryGetUvLength(stream, 3, root, MeshInputLimit, out var larger) ||
            retained.CanFitUv(larger)
            || MeshStencilUploadLayout.TryGetUvLength(stream, 2, ulong.MaxValue, MeshInputLimit, out _) ||
            MeshStencilUploadLayout.TryGetUvLength(stream, 2, root, 140, out _) ||
            MeshStencilUploadLayout.TryGetUvLength(stream with { Format = 7 }, 2, root, MeshInputLimit, out _))
        {
            throw new InvalidOperationException("Mesh retained upload and live range contracts failed.");
        }

        Span<byte> material = stackalloc byte[304];
        Span<byte> snapshot = stackalloc byte[MeshStencilUploadLayout.ConstantsAllocation];
        material.Clear();
        snapshot.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(material[0x64..], 0x000000FF);

        if (!TryWriteMeshColorProbeConstants(material, 1, snapshot, out _) ||
            BinaryPrimitives.ReadSingleLittleEndian(snapshot[MeshStencilProjection.HostConstantBytes..]) != 1.0f ||
            TryWriteMeshColorProbeConstants(material, 0, snapshot, out _) ||
            TryWriteMeshColorProbeConstants(material, 2, snapshot, out _))
        {
            throw new InvalidOperationException("Mesh diagnostic palette count contract failed.");
        }

        Span<byte> twoMaterials = stackalloc byte[608];
        twoMaterials.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(twoMaterials[0x64..], 0x000000FF);
        BinaryPrimitives.WriteUInt32LittleEndian(twoMaterials[(304 + 0x64)..], 0x0000FF00);
        BinaryPrimitives.WriteSingleLittleEndian(twoMaterials[(304 + 0xAC)..], 0.25f);

        if (!TryWriteMeshColorProbeConstants(twoMaterials, 2, snapshot, out _) ||
            BinaryPrimitives.ReadSingleLittleEndian(snapshot[MeshStencilProjection.HostConstantBytes..]) != 0.75f ||
            BinaryPrimitives.ReadSingleLittleEndian(snapshot[(MeshStencilProjection.HostConstantBytes + 4)..]) != 0.25f)
        {
            throw new InvalidOperationException("Mesh diagnostic two-material palette regression failed.");
        }

        BinaryPrimitives.WriteSingleLittleEndian(twoMaterials[(304 + 0xAC)..], float.NaN);

        if (TryWriteMeshColorProbeConstants(twoMaterials, 2, snapshot, out _))
        {
            throw new InvalidOperationException("Mesh diagnostic palette accepted non-finite opacity.");
        }

        Console.WriteLine(
            "[graphics-probe] Mesh retained upload/live UV range and diagnostic palette count contracts passed (CPU only).");
    }

    private static void VerifyMeshStencilDispatchGpu(nint queue)
    {
        VerifyMeshSubmissionRanges();
        MeshStencilStateContract.Verify();

        if (!EnableMeshStencilProbe)
        {
            return;
        }

        var options = new D3D12_FEATURE_DATA_D3D12_OPTIONS7();
        var result = (int)_host->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_D3D12_OPTIONS7, &options,
            (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS7));

        if (result < 0 || options.MeshShaderTier == D3D12_MESH_SHADER_TIER.D3D12_MESH_SHADER_TIER_NOT_SUPPORTED)
        {
            Console.WriteLine("[graphics-probe] Mesh stencil GPU readback unavailable on this adapter.");

            return;
        }

        // Both observed title masks, including clearing a bit as well as setting it.
        VerifyMeshStencilDispatchGpu(queue, MeshStencilProbeMaskOne, byte.MaxValue);
        VerifyMeshStencilDispatchGpu(queue, MeshStencilProbeMaskOne, 0);
        VerifyMeshStencilDispatchGpu(queue, MeshStencilProbeMaskTwo, byte.MaxValue);
        VerifyMeshStencilDispatchGpu(queue, MeshStencilProbeMaskTwo, 0);
    }

    private static void VerifyMeshStencilDispatchGpu(nint queue, byte writeMask, byte reference)
    {
        var initialStencil = reference == 0
            ? (byte)(MeshStencilProbeInitialStencil | writeMask)
            : (byte)(MeshStencilProbeInitialStencil & ~writeMask);
        var pipeline = GetMeshStencilPipeline(writeMask);

        RequireHostObject(pipeline.Root, "mesh stencil probe root signature");
        RequireHostObject(pipeline.Pipeline, "mesh stencil probe pipeline");

        var layout = new MeshStencilUploadLayout(MeshStencilProbeGeometryBytes,
            MeshStencilProbeVertexCount * MeshStencilProbeUvStride);
        Span<byte> upload = stackalloc byte[layout.Capacity];

        FillMeshStencilProbeUpload(upload, layout);

        var depthDescription = new ResourceDescription
        {
            Dimension = (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_TEXTURE2D,
            Width = MeshStencilProbeExtent,
            Height = MeshStencilProbeExtent,
            DepthOrArraySize = 1,
            MipLevels = 1,
            Format = HostTextureViewFormats.DepthStencilTypeless,
            SampleCount = 1,
            Flags = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL
        };
        const uint common = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON;
        const uint depthWrite = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE;
        nint depth = 0;
        nint depthHeap = 0;
        nint readback = 0;
        void* meshCommands = null;

        try
        {
            CheckHostResult(CreateHostResource(depthDescription, (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT,
                common, &depth), "mesh stencil probe depth-stencil texture");
            RequireHostObject(depth, "mesh stencil probe depth-stencil texture");

            var footprints = stackalloc D3D12_PLACED_SUBRESOURCE_FOOTPRINT[MeshStencilProbePlaneCount];
            var bytes = GetMeshStencilProbeFootprints(depth, footprints);
            CheckHostResult(CreateHostResource(HostBufferDescription(bytes),
                    (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK, CopyDestination, &readback),
                "mesh stencil probe readback buffer");
            RequireHostObject(readback, "mesh stencil probe readback buffer");

            depthHeap = CreateEntityMaskProbeHeap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_DSV, 1);

            var dsv = ((ID3D12DescriptorHeap*)depthHeap)->GetCPUDescriptorHandleForHeapStart();
            var depthView = new D3D12_DEPTH_STENCIL_VIEW_DESC
            {
                Format = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT_S8X24_UINT,
                ViewDimension = D3D12_DSV_DIMENSION.D3D12_DSV_DIMENSION_TEXTURE2D
            };

            _host->CreateDepthStencilView((ID3D12Resource*)depth, &depthView, dsv);

            using var utility = AcquireUtilityContext((ulong)layout.Capacity, 2);

            MapPlanarColorUpload(utility.Upload, upload);

            var commands = (ID3D12GraphicsCommandList*)utility.List;
            var meshListId = MeshList6Id;

            CheckHostResult(commands->QueryInterface(&meshListId, &meshCommands), "mesh stencil probe command list");
            RequireHostObject((nint)meshCommands, "mesh stencil probe command list");

            var resource = (ID3D12Resource*)utility.Upload;
            var shaderHeap = (ID3D12DescriptorHeap*)utility.Heap;
            var descriptor = shaderHeap->GetCPUDescriptorHandleForHeapStart();
            var descriptorStride = _host->GetDescriptorHandleIncrementSize(
                D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);

            WriteMeshRawSrv(resource, descriptor, MeshStencilUploadLayout.ConstantsAllocation, layout.GeometryBytes);
            descriptor.ptr += descriptorStride;
            WriteMeshRawSrv(resource, descriptor, layout.UvOffset, layout.UvBytes);

            var viewport = new D3D12_VIEWPORT
                { Width = MeshStencilProbeExtent, Height = MeshStencilProbeExtent, MaxDepth = 1.0f };
            var scissor = new RECT { right = MeshStencilProbeExtent, bottom = MeshStencilProbeExtent };

            TransitionHostResource(utility.List, depth, common, depthWrite);
            commands->ClearDepthStencilView(dsv, D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_DEPTH |
                                                 D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_STENCIL, MeshStencilProbeDepth,
                initialStencil,
                0, null);
            commands->SetDescriptorHeaps(1, &shaderHeap);
            commands->SetPipelineState((ID3D12PipelineState*)pipeline.Pipeline);
            commands->SetGraphicsRootSignature((ID3D12RootSignature*)pipeline.Root);
            commands->SetGraphicsRootDescriptorTable(0, shaderHeap->GetGPUDescriptorHandleForHeapStart());
            commands->SetGraphicsRootConstantBufferView(1, resource->GetGPUVirtualAddress());
            commands->RSSetViewports(1, &viewport);
            commands->RSSetScissorRects(1, &scissor);
            commands->OMSetStencilRef(reference);
            commands->OMSetRenderTargets(0, null, false, &dsv);
            ((ID3D12GraphicsCommandList6*)meshCommands)->DispatchMesh(MeshStencilProbeGroups, 1, 1);
            commands->OMSetRenderTargets(0, null, false, null);
            TransitionHostResource(utility.List, depth, depthWrite, CopySource);
            CopyEntityMaskProbePlane(commands, depth, MeshStencilProbeDepthPlane, readback,
                footprints[MeshStencilProbeDepthPlane]);
            CopyEntityMaskProbePlane(commands, depth, MeshStencilProbeStencilPlane, readback,
                footprints[MeshStencilProbeStencilPlane]);
            utility.SubmitAndWait(queue);

            VerifyMeshStencilProbeReadback(readback, bytes, footprints, writeMask, reference, initialStencil);

            Console.WriteLine(
                $"[graphics-probe] Mesh stencil dispatch coverage, write mask, and depth preservation passed GPU readback; "
                +
                $"mask=0x{writeMask:X2}; reference=0x{reference:X2}.");
        }
        finally
        {
            ReleaseHostObject((nint)meshCommands);
            ReleaseHostObject(readback);
            ReleaseHostObject(depthHeap);
            ReleaseHostObject(depth);
        }
    }

    private static ulong GetMeshStencilProbeFootprints(nint depth, D3D12_PLACED_SUBRESOURCE_FOOTPRINT* footprints)
    {
        var description = ((ID3D12Resource*)depth)->GetDesc();
        var rowBytes = stackalloc ulong[MeshStencilProbePlaneCount];
        ulong bytes = 0;

        _host->GetCopyableFootprints(&description, 0, MeshStencilProbePlaneCount, 0, footprints, null, rowBytes,
            &bytes);

        if (bytes is 0 or ulong.MaxValue ||
            rowBytes[MeshStencilProbeDepthPlane] != MeshStencilProbeExtent * sizeof(float) ||
            rowBytes[MeshStencilProbeStencilPlane] != MeshStencilProbeExtent)
        {
            throw new InvalidOperationException("Mesh stencil probe cannot determine a valid depth-stencil footprint.");
        }

        for (var plane = 0; plane < MeshStencilProbePlaneCount; plane++)
        {
            var footprint = footprints[plane];
            var requiredBytes = (ulong)footprint.Footprint.RowPitch * (MeshStencilProbeExtent - 1) + rowBytes[plane];

            if (footprint.Footprint.Width != MeshStencilProbeExtent ||
                footprint.Footprint.Height != MeshStencilProbeExtent ||
                footprint.Footprint.RowPitch < rowBytes[plane] ||
                footprint.Offset > bytes || requiredBytes > bytes - footprint.Offset)
            {
                throw new InvalidOperationException(
                    "Mesh stencil probe footprint exceeds the expected readback range.");
            }
        }

        return bytes;
    }

    private static void FillMeshStencilProbeUpload(Span<byte> upload, in MeshStencilUploadLayout layout)
    {
        const uint meshGroupHeader = 0x80000001;
        const int primitiveWordCountOffset = 4;
        const int meshletCountWordOffset = 12;
        const int firstPrimitiveOffset = 28;
        const int firstVertexReferenceOffset = 32;
        const uint primitiveCorners = (1U << 7) | (2U << 14);
        const uint floatUvFormat = 2;

        upload.Clear();

        var geometry = upload.Slice(MeshStencilUploadLayout.ConstantsAllocation, layout.GeometryLength);

        BinaryPrimitives.WriteUInt32LittleEndian(geometry, meshGroupHeader);
        BinaryPrimitives.WriteUInt32LittleEndian(geometry[primitiveWordCountOffset..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(geometry[meshletCountWordOffset..], MeshStencilProbeVertexCount - 1);
        BinaryPrimitives.WriteUInt32LittleEndian(geometry[firstPrimitiveOffset..], primitiveCorners);

        for (var vertex = 0; vertex < MeshStencilProbeVertexCount; vertex++)
        {
            var reference = firstVertexReferenceOffset + vertex * sizeof(ushort);

            BinaryPrimitives.WriteUInt16LittleEndian(geometry[reference..], (ushort)vertex);
        }

        ReadOnlySpan<Vector2> positions =
        [
            new(MeshStencilProbeOrigin, MeshStencilProbeOrigin),
            new(MeshStencilProbeRight, MeshStencilProbeOrigin),
            new(MeshStencilProbeOrigin, MeshStencilProbeBottom)
        ];
        var uv = upload.Slice(layout.UvOffset, layout.UvLength);

        for (var vertex = 0; vertex < positions.Length; vertex++)
        {
            var offset = vertex * MeshStencilProbeUvStride;

            BinaryPrimitives.WriteSingleLittleEndian(uv[offset..], positions[vertex].X / MeshStencilProbeExtent);
            BinaryPrimitives.WriteSingleLittleEndian(uv[(offset + sizeof(float))..],
                positions[vertex].Y / MeshStencilProbeExtent);
        }

        var projection = new MeshStencilProjection(0, Vector3.UnitX, Vector3.UnitY, Vector2.Zero, 1.0f);
        var stream = new MeshVertexStream(0, floatUvFormat, MeshStencilProbeUvStride, 0, MeshStencilProbeUvStride);

        if (!projection.TryWriteHostConstants(stream, MeshStencilProbeGroups, upload) ||
            !projection.TryValidateVertices(geometry, uv, stream, MeshStencilProbeGroups))
        {
            throw new InvalidOperationException("Authored mesh stencil probe data failed geometry validation.");
        }
    }

    private static void VerifyMeshStencilProbeReadback(nint readback, ulong bytes,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT* footprints, byte writeMask, byte reference, byte initialStencil)
    {
        var resource = (ID3D12Resource*)readback;
        var readRange = new D3D12_RANGE { End = checked((nuint)bytes) };
        void* mapping = null;

        CheckHostResult(resource->Map(0, &readRange, &mapping), "mesh stencil probe readback map");

        try
        {
            if (mapping == null)
            {
                throw new InvalidOperationException("Mesh stencil probe readback mapping is null.");
            }

            for (var row = 0; row < MeshStencilProbeExtent; row++)
            {
                var depth = (float*)EntityMaskProbeReadbackRow((byte*)mapping, footprints[MeshStencilProbeDepthPlane],
                    row);
                var stencil = EntityMaskProbeReadbackRow((byte*)mapping, footprints[MeshStencilProbeStencilPlane], row);

                for (var column = 0; column < MeshStencilProbeExtent; column++)
                {
                    var offsetX = column + 0.5f - MeshStencilProbeOrigin;
                    var offsetY = row + 0.5f - MeshStencilProbeOrigin;
                    var covered = offsetX > 0 && offsetY > 0 &&
                                  offsetX / (MeshStencilProbeRight - MeshStencilProbeOrigin) +
                                  offsetY / (MeshStencilProbeBottom - MeshStencilProbeOrigin) < 1.0f;
                    var expectedStencil = covered
                        ? (initialStencil & ~writeMask) | (reference & writeMask)
                        : initialStencil;

                    if (!float.IsFinite(depth[column]) ||
                        MathF.Abs(depth[column] - MeshStencilProbeDepth) > MeshStencilProbeDepthTolerance ||
                        stencil[column] != expectedStencil)
                    {
                        throw new InvalidOperationException($"Mesh stencil probe pixel ({column}, {row}) expected " +
                                                            $"stencil 0x{expectedStencil:X2} and depth {MeshStencilProbeDepth:R}. "
                                                            +
                                                            $"Read stencil 0x{stencil[column]:X2} and depth {depth[column]:R}.");
                    }
                }
            }
        }
        finally
        {
            var written = default(D3D12_RANGE);

            resource->Unmap(0, &written);
        }
    }
}
