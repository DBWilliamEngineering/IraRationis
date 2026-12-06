// /*
//  * @file MeshStencilExecutionProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\MeshStencilExecutionProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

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
        var retained = new MeshStencilUploadLayout(
            GeometryLength: 38,
            UvLength: 24);

        var stream = new MeshVertexStream(
            HeaderOffset: 12,
            Format: 2,
            Stride: 8,
            BaseOffset: 128,
            ElementBytes: 8);

        const ulong root = 0x10000;

        if (!retained.CanFitGeometry(bytes: 36)
            || !retained.CanFitGeometry(bytes: 48)
            || retained.CanFitGeometry(bytes: 49)
            || retained.CanFitGeometry(bytes: 0)
            || !retained.CanFitUv(bytes: 16)
            || retained.CanFitUv(bytes: 25)
            || !MeshStencilUploadLayout.TryGetUvLength(
                stream: stream,
                maximumReference: 1,
                root: root,
                inputLimit: MeshInputLimit,
                bytes: out var shorter)
            || shorter != 16
            || !MeshStencilUploadLayout.TryGetUvLength(
                stream: stream,
                maximumReference: 2,
                root: root,
                inputLimit: MeshInputLimit,
                bytes: out var exact)
            || exact != 24
            || !MeshStencilUploadLayout.TryGetUvLength(
                stream: stream,
                maximumReference: 3,
                root: root,
                inputLimit: MeshInputLimit,
                bytes: out var larger)
            || retained.CanFitUv(bytes: larger)
            || MeshStencilUploadLayout.TryGetUvLength(
                stream: stream,
                maximumReference: 2,
                root: ulong.MaxValue,
                inputLimit: MeshInputLimit,
                bytes: out var _)
            || MeshStencilUploadLayout.TryGetUvLength(
                stream: stream,
                maximumReference: 2,
                root: root,
                inputLimit: 140,
                bytes: out var _)
            || MeshStencilUploadLayout.TryGetUvLength(
                stream: stream with { Format = 7 },
                maximumReference: 2,
                root: root,
                inputLimit: MeshInputLimit,
                bytes: out var _))
        {
            throw new InvalidOperationException(message: "Mesh retained upload and live range contracts failed.");
        }

        Span<byte> material = stackalloc byte[304];
        Span<byte> snapshot = stackalloc byte[MeshStencilUploadLayout.ConstantsAllocation];
        material.Clear();
        snapshot.Clear();

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: material[0x64..],
            value: 0x000000FF);

        if (!TryWriteMeshColorProbeConstants(
                materials: material,
                materialCount: 1,
                snapshot: snapshot,
                reason: out var _)
            || BinaryPrimitives.ReadSingleLittleEndian(source: snapshot[MeshStencilProjection.HostConstantBytes..])
            != 1.0f
            || TryWriteMeshColorProbeConstants(
                materials: material,
                materialCount: 0,
                snapshot: snapshot,
                reason: out var _)
            || TryWriteMeshColorProbeConstants(
                materials: material,
                materialCount: 2,
                snapshot: snapshot,
                reason: out var _))
        {
            throw new InvalidOperationException(message: "Mesh diagnostic palette count contract failed.");
        }

        Span<byte> twoMaterials = stackalloc byte[608];
        twoMaterials.Clear();

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: twoMaterials[0x64..],
            value: 0x000000FF);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: twoMaterials[(304 + 0x64)..],
            value: 0x0000FF00);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: twoMaterials[(304 + 0xAC)..],
            value: 0.25f);

        if (!TryWriteMeshColorProbeConstants(
                materials: twoMaterials,
                materialCount: 2,
                snapshot: snapshot,
                reason: out var _)
            || BinaryPrimitives.ReadSingleLittleEndian(source: snapshot[MeshStencilProjection.HostConstantBytes..])
            != 0.75f
            || BinaryPrimitives.ReadSingleLittleEndian(
                source: snapshot[(MeshStencilProjection.HostConstantBytes + 4)..])
            != 0.25f)
        {
            throw new InvalidOperationException(message: "Mesh diagnostic two-material palette regression failed.");
        }

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: twoMaterials[(304 + 0xAC)..],
            value: float.NaN);

        if (TryWriteMeshColorProbeConstants(
                materials: twoMaterials,
                materialCount: 2,
                snapshot: snapshot,
                reason: out var _))
        {
            throw new InvalidOperationException(message: "Mesh diagnostic palette accepted non-finite opacity.");
        }

        Console.WriteLine(
            value:
            "[graphics-probe] Mesh retained upload/live UV range and diagnostic palette count contracts passed (CPU only).");
    }

    private static void VerifyMeshStencilDispatchGpu(
        nint queue)
    {
        VerifyMeshSubmissionRanges();
        MeshStencilStateContract.Verify();

        if (!EnableMeshStencilProbe)
        {
            return;
        }

        var options = new D3D12_FEATURE_DATA_D3D12_OPTIONS7();

        var result = (int)_host->CheckFeatureSupport(
            Feature: D3D12_FEATURE.D3D12_FEATURE_D3D12_OPTIONS7,
            pFeatureSupportData: &options,
            FeatureSupportDataSize: (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS7));

        if (result < 0 || options.MeshShaderTier == D3D12_MESH_SHADER_TIER.D3D12_MESH_SHADER_TIER_NOT_SUPPORTED)
        {
            Console.WriteLine(value: "[graphics-probe] Mesh stencil GPU readback unavailable on this adapter.");

            return;
        }

        // Both observed title masks, including clearing a bit as well as setting it.
        VerifyMeshStencilDispatchGpu(
            queue: queue,
            writeMask: MeshStencilProbeMaskOne,
            reference: byte.MaxValue);

        VerifyMeshStencilDispatchGpu(
            queue: queue,
            writeMask: MeshStencilProbeMaskOne,
            reference: 0);

        VerifyMeshStencilDispatchGpu(
            queue: queue,
            writeMask: MeshStencilProbeMaskTwo,
            reference: byte.MaxValue);

        VerifyMeshStencilDispatchGpu(
            queue: queue,
            writeMask: MeshStencilProbeMaskTwo,
            reference: 0);
    }

    private static void VerifyMeshStencilDispatchGpu(
        nint queue,
        byte writeMask,
        byte reference)
    {
        var initialStencil = reference == 0
            ? (byte)(MeshStencilProbeInitialStencil | writeMask)
            : (byte)(MeshStencilProbeInitialStencil & ~writeMask);

        var pipeline = GetMeshStencilPipeline(writeMask: writeMask);

        RequireHostObject(
            value: pipeline.Root,
            name: "mesh stencil probe root signature");

        RequireHostObject(
            value: pipeline.Pipeline,
            name: "mesh stencil probe pipeline");

        var layout = new MeshStencilUploadLayout(
            GeometryLength: MeshStencilProbeGeometryBytes,
            UvLength: MeshStencilProbeVertexCount * MeshStencilProbeUvStride);

        Span<byte> upload = stackalloc byte[layout.Capacity];

        FillMeshStencilProbeUpload(
            upload: upload,
            layout: layout);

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
            CheckHostResult(
                resultCode: CreateHostResource(
                    description: depthDescription,
                    heapKind: (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT,
                    state: common,
                    output: &depth),
                operation: "mesh stencil probe depth-stencil texture");

            RequireHostObject(
                value: depth,
                name: "mesh stencil probe depth-stencil texture");

            var footprints = stackalloc D3D12_PLACED_SUBRESOURCE_FOOTPRINT[MeshStencilProbePlaneCount];

            var bytes = GetMeshStencilProbeFootprints(
                depth: depth,
                footprints: footprints);

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: bytes),
                    heapKind: (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK,
                    state: CopyDestination,
                    output: &readback),
                operation: "mesh stencil probe readback buffer");

            RequireHostObject(
                value: readback,
                name: "mesh stencil probe readback buffer");

            depthHeap = CreateEntityMaskProbeHeap(
                type: D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_DSV,
                count: 1);

            var dsv = ((ID3D12DescriptorHeap*)depthHeap)->GetCPUDescriptorHandleForHeapStart();

            var depthView = new D3D12_DEPTH_STENCIL_VIEW_DESC
            {
                Format = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT_S8X24_UINT,
                ViewDimension = D3D12_DSV_DIMENSION.D3D12_DSV_DIMENSION_TEXTURE2D
            };

            _host->CreateDepthStencilView(
                pResource: (ID3D12Resource*)depth,
                pDesc: &depthView,
                DestDescriptor: dsv);

            using var utility = AcquireUtilityContext(
                uploadBytes: (ulong)layout.Capacity,
                descriptorCount: 2);

            MapPlanarColorUpload(
                host: utility.Upload,
                snapshot: upload);

            var commands = (ID3D12GraphicsCommandList*)utility.List;
            var meshListId = MeshList6Id;

            CheckHostResult(
                resultCode: commands->QueryInterface(
                    riid: &meshListId,
                    ppvObject: &meshCommands),
                operation: "mesh stencil probe command list");

            RequireHostObject(
                value: (nint)meshCommands,
                name: "mesh stencil probe command list");

            var resource = (ID3D12Resource*)utility.Upload;
            var shaderHeap = (ID3D12DescriptorHeap*)utility.Heap;
            var descriptor = shaderHeap->GetCPUDescriptorHandleForHeapStart();

            var descriptorStride = _host->GetDescriptorHandleIncrementSize(
                DescriptorHeapType: D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);

            WriteMeshRawSrv(
                resource: resource,
                cpu: descriptor,
                offset: MeshStencilUploadLayout.ConstantsAllocation,
                bytes: layout.GeometryBytes);

            descriptor.ptr += descriptorStride;

            WriteMeshRawSrv(
                resource: resource,
                cpu: descriptor,
                offset: layout.UvOffset,
                bytes: layout.UvBytes);

            var viewport = new D3D12_VIEWPORT
                { Width = MeshStencilProbeExtent, Height = MeshStencilProbeExtent, MaxDepth = 1.0f };

            var scissor = new RECT { right = MeshStencilProbeExtent, bottom = MeshStencilProbeExtent };

            TransitionHostResource(
                list: utility.List,
                resource: depth,
                before: common,
                after: depthWrite);

            commands->ClearDepthStencilView(
                DepthStencilView: dsv,
                ClearFlags: D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_DEPTH | D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_STENCIL,
                Depth: MeshStencilProbeDepth,
                Stencil: initialStencil,
                NumRects: 0,
                pRects: null);

            commands->SetDescriptorHeaps(
                NumDescriptorHeaps: 1,
                ppDescriptorHeaps: &shaderHeap);

            commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)pipeline.Pipeline);
            commands->SetGraphicsRootSignature(pRootSignature: (ID3D12RootSignature*)pipeline.Root);

            commands->SetGraphicsRootDescriptorTable(
                RootParameterIndex: 0,
                BaseDescriptor: shaderHeap->GetGPUDescriptorHandleForHeapStart());

            commands->SetGraphicsRootConstantBufferView(
                RootParameterIndex: 1,
                BufferLocation: resource->GetGPUVirtualAddress());

            commands->RSSetViewports(
                NumViewports: 1,
                pViewports: &viewport);

            commands->RSSetScissorRects(
                NumRects: 1,
                pRects: &scissor);

            commands->OMSetStencilRef(StencilRef: reference);

            commands->OMSetRenderTargets(
                NumRenderTargetDescriptors: 0,
                pRenderTargetDescriptors: null,
                RTsSingleHandleToDescriptorRange: false,
                pDepthStencilDescriptor: &dsv);

            ((ID3D12GraphicsCommandList6*)meshCommands)->DispatchMesh(
                ThreadGroupCountX: MeshStencilProbeGroups,
                ThreadGroupCountY: 1,
                ThreadGroupCountZ: 1);

            commands->OMSetRenderTargets(
                NumRenderTargetDescriptors: 0,
                pRenderTargetDescriptors: null,
                RTsSingleHandleToDescriptorRange: false,
                pDepthStencilDescriptor: null);

            TransitionHostResource(
                list: utility.List,
                resource: depth,
                before: depthWrite,
                after: CopySource);

            CopyEntityMaskProbePlane(
                commands: commands,
                resource: depth,
                plane: MeshStencilProbeDepthPlane,
                readback: readback,
                footprint: footprints[MeshStencilProbeDepthPlane]);

            CopyEntityMaskProbePlane(
                commands: commands,
                resource: depth,
                plane: MeshStencilProbeStencilPlane,
                readback: readback,
                footprint: footprints[MeshStencilProbeStencilPlane]);

            utility.SubmitAndWait(queue: queue);

            VerifyMeshStencilProbeReadback(
                readback: readback,
                bytes: bytes,
                footprints: footprints,
                writeMask: writeMask,
                reference: reference,
                initialStencil: initialStencil);

            Console.WriteLine(
                value:
                $"[graphics-probe] Mesh stencil dispatch coverage, write mask, and depth preservation passed GPU readback; "
                + $"mask=0x{writeMask:X2}; reference=0x{reference:X2}.");
        }
        finally
        {
            ReleaseHostObject(value: (nint)meshCommands);
            ReleaseHostObject(value: readback);
            ReleaseHostObject(value: depthHeap);
            ReleaseHostObject(value: depth);
        }
    }

    private static ulong GetMeshStencilProbeFootprints(
        nint depth,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT* footprints)
    {
        var description = ((ID3D12Resource*)depth)->GetDesc();
        var rowBytes = stackalloc ulong[MeshStencilProbePlaneCount];
        ulong bytes = 0;

        _host->GetCopyableFootprints(
            pResourceDesc: &description,
            FirstSubresource: 0,
            NumSubresources: MeshStencilProbePlaneCount,
            BaseOffset: 0,
            pLayouts: footprints,
            pNumRows: null,
            pRowSizeInBytes: rowBytes,
            pTotalBytes: &bytes);

        if (bytes is 0 or ulong.MaxValue
            || rowBytes[MeshStencilProbeDepthPlane] != MeshStencilProbeExtent * sizeof(float)
            || rowBytes[MeshStencilProbeStencilPlane] != MeshStencilProbeExtent)
        {
            throw new InvalidOperationException(
                message: "Mesh stencil probe cannot determine a valid depth-stencil footprint.");
        }

        for (var plane = 0; plane < MeshStencilProbePlaneCount; plane++)
        {
            var footprint = footprints[plane];
            var requiredBytes = (ulong)footprint.Footprint.RowPitch * (MeshStencilProbeExtent - 1) + rowBytes[plane];

            if (footprint.Footprint.Width != MeshStencilProbeExtent
                || footprint.Footprint.Height != MeshStencilProbeExtent
                || footprint.Footprint.RowPitch < rowBytes[plane]
                || footprint.Offset > bytes
                || requiredBytes > bytes - footprint.Offset)
            {
                throw new InvalidOperationException(
                    message: "Mesh stencil probe footprint exceeds the expected readback range.");
            }
        }

        return bytes;
    }

    private static void FillMeshStencilProbeUpload(
        Span<byte> upload,
        in MeshStencilUploadLayout layout)
    {
        const uint meshGroupHeader = 0x80000001;
        const int primitiveWordCountOffset = 4;
        const int meshletCountWordOffset = 12;
        const int firstPrimitiveOffset = 28;
        const int firstVertexReferenceOffset = 32;
        const uint primitiveCorners = (1U << 7) | (2U << 14);
        const uint floatUvFormat = 2;

        upload.Clear();

        var geometry = upload.Slice(
            start: MeshStencilUploadLayout.ConstantsAllocation,
            length: layout.GeometryLength);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: geometry,
            value: meshGroupHeader);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: geometry[primitiveWordCountOffset..],
            value: 1);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: geometry[meshletCountWordOffset..],
            value: MeshStencilProbeVertexCount - 1);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: geometry[firstPrimitiveOffset..],
            value: primitiveCorners);

        for (var vertex = 0; vertex < MeshStencilProbeVertexCount; vertex++)
        {
            var reference = firstVertexReferenceOffset + vertex * sizeof(ushort);

            BinaryPrimitives.WriteUInt16LittleEndian(
                destination: geometry[reference..],
                value: (ushort)vertex);
        }

        ReadOnlySpan<Vector2> positions =
        [
            new(
                x: MeshStencilProbeOrigin,
                y: MeshStencilProbeOrigin),
            new(
                x: MeshStencilProbeRight,
                y: MeshStencilProbeOrigin),
            new(
                x: MeshStencilProbeOrigin,
                y: MeshStencilProbeBottom)
        ];

        var uv = upload.Slice(
            start: layout.UvOffset,
            length: layout.UvLength);

        for (var vertex = 0; vertex < positions.Length; vertex++)
        {
            var offset = vertex * MeshStencilProbeUvStride;

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: uv[offset..],
                value: positions[index: vertex].X / MeshStencilProbeExtent);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: uv[(offset + sizeof(float))..],
                value: positions[index: vertex].Y / MeshStencilProbeExtent);
        }

        var projection = new MeshStencilProjection(
            UvSelector: 0,
            RowX: Vector3.UnitX,
            RowY: Vector3.UnitY,
            Bias: Vector2.Zero,
            UvScale: 1.0f);

        var stream = new MeshVertexStream(
            HeaderOffset: 0,
            Format: floatUvFormat,
            Stride: MeshStencilProbeUvStride,
            BaseOffset: 0,
            ElementBytes: MeshStencilProbeUvStride);

        if (!projection.TryWriteHostConstants(
                descriptor: stream,
                groups: MeshStencilProbeGroups,
                destination: upload)
            || !projection.TryValidateVertices(
                meshlets: geometry,
                stream: uv,
                descriptor: stream,
                dispatchGroups: MeshStencilProbeGroups))
        {
            throw new InvalidOperationException(
                message: "Authored mesh stencil probe data failed geometry validation.");
        }
    }

    private static void VerifyMeshStencilProbeReadback(
        nint readback,
        ulong bytes,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT* footprints,
        byte writeMask,
        byte reference,
        byte initialStencil)
    {
        var resource = (ID3D12Resource*)readback;
        var readRange = new D3D12_RANGE { End = checked((nuint)bytes) };
        void* mapping = null;

        CheckHostResult(
            resultCode: resource->Map(
                Subresource: 0,
                pReadRange: &readRange,
                ppData: &mapping),
            operation: "mesh stencil probe readback map");

        try
        {
            if (mapping == null)
            {
                throw new InvalidOperationException(message: "Mesh stencil probe readback mapping is null.");
            }

            for (var row = 0; row < MeshStencilProbeExtent; row++)
            {
                var depth = (float*)EntityMaskProbeReadbackRow(
                    data: (byte*)mapping,
                    layout: footprints[MeshStencilProbeDepthPlane],
                    row: row);

                var stencil = EntityMaskProbeReadbackRow(
                    data: (byte*)mapping,
                    layout: footprints[MeshStencilProbeStencilPlane],
                    row: row);

                for (var column = 0; column < MeshStencilProbeExtent; column++)
                {
                    var offsetX = column + 0.5f - MeshStencilProbeOrigin;
                    var offsetY = row + 0.5f - MeshStencilProbeOrigin;

                    var covered = offsetX > 0
                        && offsetY > 0
                        && offsetX / (MeshStencilProbeRight - MeshStencilProbeOrigin)
                        + offsetY / (MeshStencilProbeBottom - MeshStencilProbeOrigin)
                        < 1.0f;

                    var expectedStencil = covered
                        ? (initialStencil & ~writeMask) | (reference & writeMask)
                        : initialStencil;

                    if (!float.IsFinite(f: depth[column])
                        || MathF.Abs(x: depth[column] - MeshStencilProbeDepth) > MeshStencilProbeDepthTolerance
                        || stencil[column] != expectedStencil)
                    {
                        throw new InvalidOperationException(
                            message: $"Mesh stencil probe pixel ({column}, {row}) expected "
                            + $"stencil 0x{expectedStencil:X2} and depth {MeshStencilProbeDepth:R}. "
                            + $"Read stencil 0x{stencil[column]:X2} and depth {depth[column]:R}.");
                    }
                }
            }
        }
        finally
        {
            var written = default(D3D12_RANGE);

            resource->Unmap(
                Subresource: 0,
                pWrittenRange: &written);
        }
    }
}
