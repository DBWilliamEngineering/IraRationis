// /*
//  * @file EntityMaskClearDepthProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\EntityMaskClearDepthProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file EntityMaskClearDepthProbe.cs
 * @description Creates the host entity-mask pipeline and verifies its color, depth and stencil writes.
 * @author Damon William
 * @date 2026-11-29
 */

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Shaders.Raster;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.D3D12_RESOURCE_STATES;
using static TerraFX.Interop.DirectX.DXGI_FORMAT;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int EntityMaskHostColorTargetCount = 3;

    private const int EntityMaskProbeExtent = 2;

    private const int EntityMaskProbeDepthSlot = EntityMaskHostColorTargetCount;

    private const int EntityMaskProbeStencilSlot = EntityMaskProbeDepthSlot + 1;

    private const int EntityMaskProbeCopyCount = EntityMaskProbeStencilSlot + 1;

    private const ulong EntityMaskCopyPlacementAlignment = 512;

    private const uint EntityMaskDefaultComponentMapping = 5768;

    private const byte EntityMaskStencilMask = byte.MaxValue;

    private const byte EntityMaskProbeInitialStencil = 0x5A;

    private const float EntityMaskMaximumSamplerLod = 12.0f;

    private const float EntityMaskProbeDepthTolerance = 0.000001f;

    private const DXGI_FORMAT EntityMaskHostDepthFormat = DXGI_FORMAT_D32_FLOAT_S8X24_UINT;

    private static ReadOnlySpan<DXGI_FORMAT> EntityMaskColorFormats
    {
        get
        {
            return [DXGI_FORMAT_R8G8B8A8_UNORM, DXGI_FORMAT_R8G8_UNORM, DXGI_FORMAT_R8G8B8A8_UNORM];
        }
    }

    private static bool TryCreateEntityMaskHostPipeline(
        out nint root,
        out nint pipeline)
    {
        root = 0;
        pipeline = 0;

        if (_host == null)
        {
            return false;
        }

        var vertex = CompileHostShader(
            source: EntityMaskClearDepthCompiler.VertexSource,
            profile: "vs_5_1",
            report: Console.Error);

        var pixel = CompileHostShader(
            source: EntityMaskClearDepthCompiler.PixelSource,
            profile: "ps_5_1",
            report: Console.Error);

        if (vertex == null || pixel == null)
        {
            return false;
        }

        var range = new D3D12_DESCRIPTOR_RANGE1
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV,
            NumDescriptors = 1
        };

        var parameter = new D3D12_ROOT_PARAMETER1
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL
        };

        parameter.Anonymous.DescriptorTable = new D3D12_ROOT_DESCRIPTOR_TABLE1
        {
            NumDescriptorRanges = 1,
            pDescriptorRanges = &range
        };

        var sampler = new D3D12_STATIC_SAMPLER_DESC
        {
            Filter = D3D12_FILTER.D3D12_FILTER_MIN_MAG_MIP_POINT,
            AddressU = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressV = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressW = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            MaxAnisotropy = 1,
            ComparisonFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_NEVER,
            MaxLOD = EntityMaskMaximumSamplerLod,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL
        };

        var signature = new D3D12_VERSIONED_ROOT_SIGNATURE_DESC
        {
            Version = D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1_1
        };

        signature.Anonymous.Desc_1_1 = new D3D12_ROOT_SIGNATURE_DESC1
        {
            NumParameters = 1,
            pParameters = &parameter,
            NumStaticSamplers = 1,
            pStaticSamplers = &sampler
        };

        nint blob = 0;
        nint errors = 0;
        void* nativeRoot = null;
        void* nativePipeline = null;

        try
        {
            var result = SerializeWorkbenchRoot(
                description: &signature,
                blob: &blob,
                errors: &errors);

            if (result < 0 || blob == 0)
            {
                Console.Error.WriteLine(value: $"[graphics] Entity-mask root serialization result=0x{result:X8}.");

                return false;
            }

            var bytes = ReadShaderBlob(
                blob: blob,
                limit: MaximumRootSignatureBytes);

            var rootId = RootSignatureId;

            fixed (byte* rootBytes = bytes)
            {
                result = CreateWorkbenchRootSignature(
                    nodes: 0,
                    data: rootBytes,
                    size: (nuint)bytes.Length,
                    iid: &rootId,
                    root: &nativeRoot);

                if (result < 0 || nativeRoot == null)
                {
                    Console.Error.WriteLine(value: $"[graphics] Entity-mask host root creation result=0x{result:X8}.");

                    return false;
                }
            }

            fixed (byte* vertexBytes = vertex)
            {
                fixed (byte* pixelBytes = pixel)
                {
                    var state = CreateEntityMaskHostState(root: (ID3D12RootSignature*)nativeRoot);

                    state.VS = new D3D12_SHADER_BYTECODE
                        { pShaderBytecode = vertexBytes, BytecodeLength = (nuint)vertex.Length };

                    state.PS = new D3D12_SHADER_BYTECODE
                        { pShaderBytecode = pixelBytes, BytecodeLength = (nuint)pixel.Length };

                    var pipelineId = PipelineId;

                    result = CreateWorkbenchGraphicsPipeline(
                        description: &state,
                        iid: &pipelineId,
                        pipeline: &nativePipeline);

                    if (result < 0 || nativePipeline == null)
                    {
                        Console.Error.WriteLine(
                            value: $"[graphics] Entity-mask host PSO creation result=0x{result:X8}.");

                        return false;
                    }
                }
            }

            root = (nint)nativeRoot;
            pipeline = (nint)nativePipeline;
            nativeRoot = null;
            nativePipeline = null;

            return true;
        }
        finally
        {
            ReleaseHostObject(value: (nint)nativePipeline);
            ReleaseHostObject(value: (nint)nativeRoot);
            ReleaseHostObject(value: errors);
            ReleaseHostObject(value: blob);
        }
    }

    private static D3D12_GRAPHICS_PIPELINE_STATE_DESC CreateEntityMaskHostState(
        ID3D12RootSignature* root)
    {
        // The captured DB_STENCIL_CONTROL assigns ZERO to front and back depth-pass operations.
        var stencil = new D3D12_DEPTH_STENCILOP_DESC
        {
            StencilFailOp = D3D12_STENCIL_OP.D3D12_STENCIL_OP_KEEP,
            StencilDepthFailOp = D3D12_STENCIL_OP.D3D12_STENCIL_OP_KEEP,
            StencilPassOp = D3D12_STENCIL_OP.D3D12_STENCIL_OP_ZERO,
            StencilFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_ALWAYS
        };

        var state = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
        {
            pRootSignature = root,
            SampleMask = uint.MaxValue,
            PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE.D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE,
            NumRenderTargets = EntityMaskHostColorTargetCount,
            DSVFormat = EntityMaskHostDepthFormat,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            RasterizerState = new D3D12_RASTERIZER_DESC
            {
                FillMode = D3D12_FILL_MODE.D3D12_FILL_MODE_SOLID,
                CullMode = D3D12_CULL_MODE.D3D12_CULL_MODE_NONE,
                FrontCounterClockwise = true,
                DepthClipEnable = true
            },
            DepthStencilState = new D3D12_DEPTH_STENCIL_DESC
            {
                DepthEnable = true,
                DepthWriteMask = D3D12_DEPTH_WRITE_MASK.D3D12_DEPTH_WRITE_MASK_ALL,
                DepthFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_ALWAYS,
                StencilEnable = true,
                StencilReadMask = EntityMaskStencilMask,
                StencilWriteMask = EntityMaskStencilMask,
                FrontFace = stencil,
                BackFace = stencil
            }
        };

        var colorTarget = new D3D12_RENDER_TARGET_BLEND_DESC
        {
            SrcBlend = D3D12_BLEND.D3D12_BLEND_ONE,
            DestBlend = D3D12_BLEND.D3D12_BLEND_ZERO,
            BlendOp = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
            SrcBlendAlpha = D3D12_BLEND.D3D12_BLEND_ONE,
            DestBlendAlpha = D3D12_BLEND.D3D12_BLEND_ZERO,
            BlendOpAlpha = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
            LogicOp = D3D12_LOGIC_OP.D3D12_LOGIC_OP_NOOP,
            RenderTargetWriteMask = (byte)D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_ALL
        };

        for (var targetIndex = 0; targetIndex < EntityMaskHostColorTargetCount; targetIndex++)
        {
            state.RTVFormats[targetIndex] = EntityMaskColorFormats[index: targetIndex];
            state.BlendState.RenderTarget[targetIndex] = colorTarget;
        }

        return state;
    }

    internal static void VerifyEntityMaskClearDepthGpu(
        nint queue)
    {
        if (!TryCreateEntityMaskHostPipeline(
                root: out var root,
                pipeline: out var pipeline))
        {
            throw new InvalidOperationException(message: "Entity-mask host root or PSO creation failed.");
        }

        Span<nint> colorTargets = stackalloc nint[EntityMaskHostColorTargetCount];
        colorTargets.Clear();
        nint depthSource = 0;
        nint depthTarget = 0;
        nint readback = 0;
        nint rtvHeap = 0;
        nint dsvHeap = 0;

        try
        {
            var rtvType = D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
            var dsvType = D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_DSV;

            rtvHeap = CreateEntityMaskProbeHeap(
                type: rtvType,
                count: EntityMaskHostColorTargetCount);

            dsvHeap = CreateEntityMaskProbeHeap(
                type: dsvType,
                count: 2);

            var renderViews = stackalloc D3D12_CPU_DESCRIPTOR_HANDLE[EntityMaskHostColorTargetCount];
            var renderView = ((ID3D12DescriptorHeap*)rtvHeap)->GetCPUDescriptorHandleForHeapStart();
            var rtvStride = _host->GetDescriptorHandleIncrementSize(DescriptorHeapType: rtvType);

            for (var targetIndex = 0; targetIndex < EntityMaskHostColorTargetCount; targetIndex++)
            {
                colorTargets[index: targetIndex] = CreateEntityMaskProbeTexture(
                    format: EntityMaskColorFormats[index: targetIndex],
                    flags: D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET);

                renderViews[targetIndex] = renderView;

                _host->CreateRenderTargetView(
                    pResource: (ID3D12Resource*)colorTargets[index: targetIndex],
                    pDesc: null,
                    DestDescriptor: renderView);

                renderView.ptr += rtvStride;
            }

            depthSource = CreateEntityMaskProbeTexture(
                format: DXGI_FORMAT_R32G8X24_TYPELESS,
                flags: D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL);

            depthTarget = CreateEntityMaskProbeTexture(
                format: DXGI_FORMAT_R32G8X24_TYPELESS,
                flags: D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL);

            var sourceView = ((ID3D12DescriptorHeap*)dsvHeap)->GetCPUDescriptorHandleForHeapStart();

            var targetView = new D3D12_CPU_DESCRIPTOR_HANDLE
                { ptr = sourceView.ptr + _host->GetDescriptorHandleIncrementSize(DescriptorHeapType: dsvType) };

            var depthView = new D3D12_DEPTH_STENCIL_VIEW_DESC
            {
                Format = EntityMaskHostDepthFormat,
                ViewDimension = D3D12_DSV_DIMENSION.D3D12_DSV_DIMENSION_TEXTURE2D
            };

            _host->CreateDepthStencilView(
                pResource: (ID3D12Resource*)depthSource,
                pDesc: &depthView,
                DestDescriptor: sourceView);

            _host->CreateDepthStencilView(
                pResource: (ID3D12Resource*)depthTarget,
                pDesc: &depthView,
                DestDescriptor: targetView);

            using var utility = AcquireUtilityContext(
                uploadBytes: 0,
                descriptorCount: 1);

            var commands = (ID3D12GraphicsCommandList*)utility.List;
            var heap = (ID3D12DescriptorHeap*)utility.Heap;

            var depthSrv = new D3D12_SHADER_RESOURCE_VIEW_DESC
            {
                Format = (DXGI_FORMAT)HostTextureViewFormats.DepthPlaneViewFormat,
                ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
                Shader4ComponentMapping = EntityMaskDefaultComponentMapping
            };

            depthSrv.Anonymous.Texture2D.MipLevels = 1;

            _host->CreateShaderResourceView(
                pResource: (ID3D12Resource*)depthSource,
                pDesc: &depthSrv,
                DestDescriptor: heap->GetCPUDescriptorHandleForHeapStart());

            RecordEntityMaskProbeInputs(
                commands: commands,
                colors: colorTargets,
                renderViews: renderViews,
                depthSource: depthSource,
                depthTarget: depthTarget,
                sourceView: sourceView,
                targetView: targetView);

            commands->SetDescriptorHeaps(
                NumDescriptorHeaps: 1,
                ppDescriptorHeaps: &heap);

            commands->SetGraphicsRootSignature(pRootSignature: (ID3D12RootSignature*)root);

            commands->SetGraphicsRootDescriptorTable(
                RootParameterIndex: 0,
                BaseDescriptor: heap->GetGPUDescriptorHandleForHeapStart());

            commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)pipeline);

            commands->IASetPrimitiveTopology(
                PrimitiveTopology: D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);

            var viewport = new D3D12_VIEWPORT
                { Width = EntityMaskProbeExtent, Height = EntityMaskProbeExtent, MaxDepth = 1.0f };

            var scissor = new RECT { right = EntityMaskProbeExtent, bottom = EntityMaskProbeExtent };

            commands->RSSetViewports(
                NumViewports: 1,
                pViewports: &viewport);

            commands->RSSetScissorRects(
                NumRects: 1,
                pRects: &scissor);

            commands->OMSetRenderTargets(
                NumRenderTargetDescriptors: EntityMaskHostColorTargetCount,
                pRenderTargetDescriptors: renderViews,
                RTsSingleHandleToDescriptorRange: false,
                pDepthStencilDescriptor: &targetView);

            commands->DrawInstanced(
                VertexCountPerInstance: 3,
                InstanceCount: 1,
                StartVertexLocation: 0,
                StartInstanceLocation: 0);

            var footprints = stackalloc D3D12_PLACED_SUBRESOURCE_FOOTPRINT[EntityMaskProbeCopyCount];

            var bytes = PlanEntityMaskProbeReadback(
                colors: colorTargets,
                depth: depthTarget,
                footprints: footprints);

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: bytes),
                    heapKind: 3,
                    state: CopyDestination,
                    output: &readback),
                operation: "entity-mask probe readback creation");

            RequireHostObject(
                value: readback,
                name: "entity-mask probe readback");

            RecordEntityMaskProbeCopies(
                commands: commands,
                colors: colorTargets,
                depth: depthTarget,
                readback: readback,
                footprints: footprints);

            utility.SubmitAndWait(queue: Host(value: queue));

            VerifyEntityMaskProbeReadback(
                readback: readback,
                bytes: bytes,
                footprints: footprints);

            Console.WriteLine(
                value:
                "[graphics-probe] Entity-mask fullscreen clear and depth copy passed GPU readback for three RTVs, depth and stencil.");
        }
        finally
        {
            foreach (var target in colorTargets)
            {
                ReleaseHostObject(value: target);
            }

            ReleaseHostObject(value: dsvHeap);
            ReleaseHostObject(value: rtvHeap);
            ReleaseHostObject(value: readback);
            ReleaseHostObject(value: depthTarget);
            ReleaseHostObject(value: depthSource);
            ReleaseHostObject(value: pipeline);
            ReleaseHostObject(value: root);
        }
    }

    private static nint CreateEntityMaskProbeHeap(
        D3D12_DESCRIPTOR_HEAP_TYPE type,
        uint count)
    {
        var description = new D3D12_DESCRIPTOR_HEAP_DESC { Type = type, NumDescriptors = count };
        var iid = DescriptorHeapId;
        void* heap = null;

        var result = (int)_host->CreateDescriptorHeap(
            pDescriptorHeapDesc: &description,
            riid: &iid,
            ppvHeap: &heap);

        if (result < 0)
        {
            ReleaseHostObject(value: (nint)heap);

            CheckHostResult(
                resultCode: result,
                operation: "entity-mask probe descriptor heap");
        }

        RequireHostObject(
            value: (nint)heap,
            name: "entity-mask probe descriptor heap");

        return ((nint)heap)!;
    }

    private static nint CreateEntityMaskProbeTexture(
        DXGI_FORMAT format,
        D3D12_RESOURCE_FLAGS flags)
    {
        var description = new ResourceDescription
        {
            Dimension = (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_TEXTURE2D,
            Width = EntityMaskProbeExtent,
            Height = EntityMaskProbeExtent,
            DepthOrArraySize = 1,
            MipLevels = 1,
            Format = (uint)format,
            SampleCount = 1,
            Flags = (uint)flags
        };

        nint resource = 0;

        var result = CreateHostResource(
            description: description,
            heapKind: 1,
            state: (uint)D3D12_RESOURCE_STATE_COMMON,
            output: &resource);

        if (result < 0)
        {
            ReleaseHostObject(value: resource);

            CheckHostResult(
                resultCode: result,
                operation: "entity-mask probe texture creation");
        }

        RequireHostObject(
            value: resource,
            name: "entity-mask probe texture");

        return resource;
    }

    private static void RecordEntityMaskProbeInputs(
        ID3D12GraphicsCommandList* commands,
        ReadOnlySpan<nint> colors,
        D3D12_CPU_DESCRIPTOR_HANDLE* renderViews,
        nint depthSource,
        nint depthTarget,
        D3D12_CPU_DESCRIPTOR_HANDLE sourceView,
        D3D12_CPU_DESCRIPTOR_HANDLE targetView)
    {
        var colorSentinel = stackalloc float[4] { 1.0f, 1.0f, 1.0f, 1.0f };

        for (var targetIndex = 0; targetIndex < colors.Length; targetIndex++)
        {
            TransitionHostResource(
                list: (nint)commands,
                resource: colors[index: targetIndex],
                before: (uint)D3D12_RESOURCE_STATE_COMMON,
                after: (uint)D3D12_RESOURCE_STATE_RENDER_TARGET);

            commands->ClearRenderTargetView(
                RenderTargetView: renderViews[targetIndex],
                ColorRGBA: colorSentinel,
                NumRects: 0,
                pRects: null);
        }

        TransitionHostResource(
            list: (nint)commands,
            resource: depthSource,
            before: (uint)D3D12_RESOURCE_STATE_COMMON,
            after: (uint)D3D12_RESOURCE_STATE_DEPTH_WRITE);

        TransitionHostResource(
            list: (nint)commands,
            resource: depthTarget,
            before: (uint)D3D12_RESOURCE_STATE_COMMON,
            after: (uint)D3D12_RESOURCE_STATE_DEPTH_WRITE);

        commands->ClearDepthStencilView(
            DepthStencilView: targetView,
            ClearFlags: D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_DEPTH | D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_STENCIL,
            Depth: 1.0f,
            Stencil: EntityMaskProbeInitialStencil,
            NumRects: 0,
            pRects: null);

        for (var row = 0; row < EntityMaskProbeExtent; row++)
        {
            for (var column = 0; column < EntityMaskProbeExtent; column++)
            {
                var rect = new RECT { left = column, top = row, right = column + 1, bottom = row + 1 };

                commands->ClearDepthStencilView(
                    DepthStencilView: sourceView,
                    ClearFlags: D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_DEPTH,
                    Depth: EntityMaskProbeDepth(
                        row: row,
                        column: column),
                    Stencil: 0,
                    NumRects: 1,
                    pRects: &rect);
            }
        }

        TransitionHostResource(
            list: (nint)commands,
            resource: depthSource,
            before: (uint)D3D12_RESOURCE_STATE_DEPTH_WRITE,
            after: (uint)D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
    }

    private static ulong PlanEntityMaskProbeReadback(
        ReadOnlySpan<nint> colors,
        nint depth,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT* footprints)
    {
        var byteOffset = 0UL;

        for (var targetIndex = 0; targetIndex < colors.Length; targetIndex++)
        {
            var texelBytes = EntityMaskColorFormats[index: targetIndex] == DXGI_FORMAT_R8G8_UNORM
                ? 2
                : 4;

            byteOffset = AddEntityMaskProbeFootprint(
                resource: colors[index: targetIndex],
                plane: 0,
                offset: byteOffset,
                texelBytes: texelBytes,
                footprint: footprints + targetIndex);
        }

        byteOffset = AddEntityMaskProbeFootprint(
            resource: depth,
            plane: 0,
            offset: byteOffset,
            texelBytes: sizeof(float),
            footprint: footprints + EntityMaskProbeDepthSlot);

        return AddEntityMaskProbeFootprint(
            resource: depth,
            plane: 1,
            offset: byteOffset,
            texelBytes: sizeof(byte),
            footprint: footprints + EntityMaskProbeStencilSlot);
    }

    private static ulong AddEntityMaskProbeFootprint(
        nint resource,
        uint plane,
        ulong offset,
        int texelBytes,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT* footprint)
    {
        var description = ((ID3D12Resource*)resource)->GetDesc();
        ulong rowBytes = 0;
        *footprint = default(D3D12_PLACED_SUBRESOURCE_FOOTPRINT);

        _host->GetCopyableFootprints(
            pResourceDesc: &description,
            FirstSubresource: plane,
            NumSubresources: 1,
            BaseOffset: offset,
            pLayouts: footprint,
            pNumRows: null,
            pRowSizeInBytes: &rowBytes,
            pTotalBytes: null);

        if (footprint->Footprint.Width != EntityMaskProbeExtent
            || footprint->Footprint.Height != EntityMaskProbeExtent
            || footprint->Offset != offset
            || rowBytes
            != (ulong)(EntityMaskProbeExtent
                * texelBytes)
            || footprint->Footprint.RowPitch < rowBytes)
        {
            throw new InvalidOperationException(message: "Entity-mask probe returned an invalid copy footprint.");
        }

        var end = footprint->Offset + footprint->Footprint.RowPitch * (ulong)EntityMaskProbeExtent;

        return (end + EntityMaskCopyPlacementAlignment - 1) & ~(EntityMaskCopyPlacementAlignment - 1);
    }

    private static void RecordEntityMaskProbeCopies(
        ID3D12GraphicsCommandList* commands,
        ReadOnlySpan<nint> colors,
        nint depth,
        nint readback,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT* footprints)
    {
        for (var targetIndex = 0; targetIndex < colors.Length; targetIndex++)
        {
            var target = colors[index: targetIndex];

            TransitionHostResource(
                list: (nint)commands,
                resource: target,
                before: (uint)D3D12_RESOURCE_STATE_RENDER_TARGET,
                after: CopySource);

            CopyEntityMaskProbePlane(
                commands: commands,
                resource: target,
                plane: 0,
                readback: readback,
                footprint: footprints[targetIndex]);
        }

        TransitionHostResource(
            list: (nint)commands,
            resource: depth,
            before: (uint)D3D12_RESOURCE_STATE_DEPTH_WRITE,
            after: CopySource);

        CopyEntityMaskProbePlane(
            commands: commands,
            resource: depth,
            plane: 0,
            readback: readback,
            footprint: footprints[EntityMaskProbeDepthSlot]);

        CopyEntityMaskProbePlane(
            commands: commands,
            resource: depth,
            plane: 1,
            readback: readback,
            footprint: footprints[EntityMaskProbeStencilSlot]);
    }

    private static void CopyEntityMaskProbePlane(
        ID3D12GraphicsCommandList* commands,
        nint resource,
        uint plane,
        nint readback,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint)
    {
        var source = new D3D12_TEXTURE_COPY_LOCATION
        {
            pResource = (ID3D12Resource*)resource,
            Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX,
            SubresourceIndex = plane
        };

        var destination = new D3D12_TEXTURE_COPY_LOCATION
        {
            pResource = (ID3D12Resource*)readback,
            Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT,
            PlacedFootprint = footprint
        };

        commands->CopyTextureRegion(
            pDst: &destination,
            DstX: 0,
            DstY: 0,
            DstZ: 0,
            pSrc: &source,
            pSrcBox: null);
    }

    private static void VerifyEntityMaskProbeReadback(
        nint readback,
        ulong bytes,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT* footprints)
    {
        var readbackResource = (ID3D12Resource*)readback;
        var range = new D3D12_RANGE { End = checked((nuint)bytes) };
        void* mapped = null;

        CheckHostResult(
            resultCode: readbackResource->Map(
                Subresource: 0,
                pReadRange: &range,
                ppData: &mapped),
            operation: "entity-mask probe readback map");

        try
        {
            if (mapped == null)
            {
                throw new InvalidOperationException(message: "Entity-mask probe readback mapping is null.");
            }

            for (var row = 0; row < EntityMaskProbeExtent; row++)
            {
                for (var targetIndex = 0; targetIndex < EntityMaskHostColorTargetCount; targetIndex++)
                {
                    var channels = EntityMaskColorFormats[index: targetIndex] == DXGI_FORMAT_R8G8_UNORM
                        ? 2
                        : 4;

                    var color = EntityMaskProbeReadbackRow(
                        data: (byte*)mapped,
                        layout: footprints[targetIndex],
                        row: row);

                    if (new ReadOnlySpan<byte>(
                            pointer: color,
                            length: EntityMaskProbeExtent * channels).ContainsAnyExcept(value: (byte)0))
                    {
                        throw new InvalidOperationException(
                            message: $"Entity-mask RTV {targetIndex} row {row} was not cleared.");
                    }
                }

                var depth = (float*)EntityMaskProbeReadbackRow(
                    data: (byte*)mapped,
                    layout: footprints[EntityMaskProbeDepthSlot],
                    row: row);

                var stencil = EntityMaskProbeReadbackRow(
                    data: (byte*)mapped,
                    layout: footprints[EntityMaskProbeStencilSlot],
                    row: row);

                for (var column = 0; column < EntityMaskProbeExtent; column++)
                {
                    var expected = EntityMaskProbeDepth(
                        row: row,
                        column: column);

                    if (!float.IsFinite(f: depth[column])
                        || Math.Abs(value: depth[column] - expected) > EntityMaskProbeDepthTolerance
                        || stencil[column] != 0)
                    {
                        throw new InvalidOperationException(
                            message: $"Entity-mask pixel ({column}, {row}) expected depth {expected:R} "
                            + $"and stencil zero. Read depth {depth[column]:R} and stencil {stencil[column]}.");
                    }
                }
            }
        }
        finally
        {
            var written = default(D3D12_RANGE);

            readbackResource->Unmap(
                Subresource: 0,
                pWrittenRange: &written);
        }
    }

    private static byte* EntityMaskProbeReadbackRow(
        byte* data,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT layout,
        int row)
    {
        return data + (nuint)layout.Offset + layout.Footprint.RowPitch * (nuint)row;
    }

    private static float EntityMaskProbeDepth(
        int row,
        int column)
    {
        const float firstDepth = 0.125f;
        const float depthIncrement = 0.25f;

        return firstDepth + (row * EntityMaskProbeExtent + column) * depthIncrement;
    }
}
