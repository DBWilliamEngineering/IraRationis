// /*
//  * @file StencilDilationProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\StencilDilationProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Buffers.Binary;
using System.Numerics;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Compute;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    // Independent host probe: real D32S8 stencil plane, RGBA8 typed UAV loads/stores,
    // barriers, and all-pixel readback. Deliberately not a guest resource producer.
    private static void VerifyStencilDilationGpu(
        nint queue)
    {
        const int extent = 16;
        const uint rowPitch = 256;
        const uint byteCount = extent * rowPitch;
        const uint common = 0;
        const uint depthWrite = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE;
        const uint shaderRead = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
        const uint renderTarget = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET;
        const uint unordered = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
        const uint colorFormat = (uint)DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;
        var feature = new D3D12_FEATURE_DATA_FORMAT_SUPPORT { Format = (DXGI_FORMAT)colorFormat };

        var required = D3D12_FORMAT_SUPPORT2.D3D12_FORMAT_SUPPORT2_UAV_TYPED_LOAD
            | D3D12_FORMAT_SUPPORT2.D3D12_FORMAT_SUPPORT2_UAV_TYPED_STORE;

        if ((int)_host->CheckFeatureSupport(
                Feature: D3D12_FEATURE.D3D12_FEATURE_FORMAT_SUPPORT,
                pFeatureSupportData: &feature,
                FeatureSupportDataSize: (uint)sizeof(D3D12_FEATURE_DATA_FORMAT_SUPPORT))
            < 0
            || (feature.Support2 & required) != required)
        {
            Console.WriteLine(
                value: "[graphics-probe] R21 RGBA8 typed UAV load/store unavailable; dilation probe skipped.");

            return;
        }

        var stencilFeature = new D3D12_FEATURE_DATA_FORMAT_SUPPORT
            { Format = (DXGI_FORMAT)StencilPlaneViewPolicy.Format };

        if ((int)_host->CheckFeatureSupport(
                Feature: D3D12_FEATURE.D3D12_FEATURE_FORMAT_SUPPORT,
                pFeatureSupportData: &stencilFeature,
                FeatureSupportDataSize: (uint)sizeof(D3D12_FEATURE_DATA_FORMAT_SUPPORT))
            < 0
            || (stencilFeature.Support1 & D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_LOAD) == 0)
        {
            Console.WriteLine(value: "[graphics-probe] R21 stencil shader load unavailable; dilation probe skipped.");

            return;
        }

        nint depth = 0, color = 0, readback = 0, dsvHeap = 0, rtvHeap = 0, root = 0, pipeline = 0;

        try
        {
            var code = CompileHostShader(
                    source: StencilMaskedDilationCompiler.HostSource,
                    profile: "cs_5_1",
                    report: Console.Out)
                ?? throw new InvalidOperationException(message: "R21 stencil dilation shader compilation failed.");

            var rootBytes = SerializeColorLutRoot()
                ?? throw new InvalidOperationException(message: "R21 stencil dilation root serialization failed.");

            var rootId = RootSignatureId;
            var pipelineId = PipelineId;
            void* native = null;

            fixed (byte* bytes = rootBytes)
            {
                var hr = CreateWorkbenchRootSignature(
                    nodes: 0,
                    data: bytes,
                    size: (nuint)rootBytes.Length,
                    iid: &rootId,
                    root: &native);

                root = (nint)native;

                CheckHostResult(
                    resultCode: hr,
                    operation: "R21 dilation root");
            }

            RequireHostObject(
                value: root,
                name: "R21 dilation root");

            native = null;

            fixed (byte* shader = code)
            {
                var description = new D3D12_COMPUTE_PIPELINE_STATE_DESC
                {
                    pRootSignature = (ID3D12RootSignature*)root,
                    CS = new D3D12_SHADER_BYTECODE { pShaderBytecode = shader, BytecodeLength = (nuint)code.Length }
                };

                var hr = CreateWorkbenchComputePipeline(
                    description: &description,
                    iid: &pipelineId,
                    pipeline: &native);

                pipeline = (nint)native;

                CheckHostResult(
                    resultCode: hr,
                    operation: "R21 dilation PSO");
            }

            RequireHostObject(
                value: pipeline,
                name: "R21 dilation PSO");

            var depthDescription = new ResourceDescription
            {
                Dimension = 3, Width = extent, Height = extent, DepthOrArraySize = 1, MipLevels = 1,
                Format = HostTextureViewFormats.DepthStencilTypeless, SampleCount = 1, Flags = 2
            };

            var colorDescription = new ResourceDescription
            {
                Dimension = 3, Width = extent, Height = extent, DepthOrArraySize = 1, MipLevels = 1,
                Format = colorFormat, SampleCount = 1, Flags = 5
            };

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: depthDescription,
                    heapKind: 1,
                    state: common,
                    output: &depth),
                operation: "R21 depth-stencil");

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: colorDescription,
                    heapKind: 1,
                    state: common,
                    output: &color),
                operation: "R21 color UAV");

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: byteCount),
                    heapKind: 3,
                    state: CopyDestination,
                    output: &readback),
                operation: "R21 dilation readback");

            RequireHostObject(
                value: depth,
                name: "R21 depth-stencil");

            RequireHostObject(
                value: color,
                name: "R21 color UAV");

            RequireHostObject(
                value: readback,
                name: "R21 dilation readback");

            dsvHeap = CreateEntityMaskProbeHeap(
                type: D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_DSV,
                count: 1);

            rtvHeap = CreateEntityMaskProbeHeap(
                type: D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV,
                count: 1);

            var dsv = ((ID3D12DescriptorHeap*)dsvHeap)->GetCPUDescriptorHandleForHeapStart();
            var rtv = ((ID3D12DescriptorHeap*)rtvHeap)->GetCPUDescriptorHandleForHeapStart();

            var depthView = new D3D12_DEPTH_STENCIL_VIEW_DESC
            {
                Format = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT_S8X24_UINT,
                ViewDimension = D3D12_DSV_DIMENSION.D3D12_DSV_DIMENSION_TEXTURE2D
            };

            _host->CreateDepthStencilView(
                pResource: (ID3D12Resource*)depth,
                pDesc: &depthView,
                DestDescriptor: dsv);

            _host->CreateRenderTargetView(
                pResource: (ID3D12Resource*)color,
                pDesc: null,
                DestDescriptor: rtv);

            using var utility = AcquireUtilityContext(
                uploadBytes: 256,
                descriptorCount: 2);

            Span<byte> parameters = stackalloc byte[256];
            parameters.Clear();

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: parameters,
                value: extent);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: parameters[4..],
                value: 1);

            MapPlanarColorUpload(
                host: utility.Upload,
                snapshot: parameters);

            var heap = (ID3D12DescriptorHeap*)utility.Heap;
            var cpu = heap->GetCPUDescriptorHandleForHeapStart();
            var srv = StencilPlaneViewPolicy.CreateHostView();

            _host->CreateShaderResourceView(
                pResource: (ID3D12Resource*)depth,
                pDesc: &srv,
                DestDescriptor: cpu);

            cpu.ptr += _host->GetDescriptorHandleIncrementSize(DescriptorHeapType: 0);

            var uav = new D3D12_UNORDERED_ACCESS_VIEW_DESC
            {
                Format = (DXGI_FORMAT)colorFormat,
                ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D
            };

            _host->CreateUnorderedAccessView(
                pResource: (ID3D12Resource*)color,
                pCounterResource: null,
                pDesc: &uav,
                DestDescriptor: cpu);

            var commands = (ID3D12GraphicsCommandList*)utility.List;

            TransitionHostResource(
                list: utility.List,
                resource: depth,
                before: common,
                after: depthWrite);

            TransitionHostResource(
                list: utility.List,
                resource: color,
                before: common,
                after: renderTarget);

            var both = D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_DEPTH | D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_STENCIL;
            var stencilOnly = D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_STENCIL;

            commands->ClearDepthStencilView(
                DepthStencilView: dsv,
                ClearFlags: both,
                Depth: 0.5f,
                Stencil: 0,
                NumRects: 0,
                pRects: null);

            var baseColor = stackalloc float[] { 0, 1, 0, 1 };
            var red = stackalloc float[] { 1, 0, 0, 1 };
            var blue = stackalloc float[] { 0, 0, 1, 1 };

            commands->ClearRenderTargetView(
                RenderTargetView: rtv,
                ColorRGBA: baseColor,
                NumRects: 0,
                pRects: null);

            var first = new RECT { left = 5, top = 4, right = 6, bottom = 5 };
            var second = new RECT { left = 4, top = 5, right = 5, bottom = 6 };
            var excluded = new RECT { left = 0, top = 1, right = 1, bottom = 2 };

            commands->ClearDepthStencilView(
                DepthStencilView: dsv,
                ClearFlags: stencilOnly,
                Depth: 0.5f,
                Stencil: 2,
                NumRects: 1,
                pRects: &first);

            commands->ClearDepthStencilView(
                DepthStencilView: dsv,
                ClearFlags: stencilOnly,
                Depth: 0.5f,
                Stencil: 2,
                NumRects: 1,
                pRects: &second);

            commands->ClearDepthStencilView(
                DepthStencilView: dsv,
                ClearFlags: stencilOnly,
                Depth: 0.5f,
                Stencil: 2,
                NumRects: 1,
                pRects: &excluded);

            commands->ClearRenderTargetView(
                RenderTargetView: rtv,
                ColorRGBA: red,
                NumRects: 1,
                pRects: &first);

            commands->ClearRenderTargetView(
                RenderTargetView: rtv,
                ColorRGBA: blue,
                NumRects: 1,
                pRects: &second);

            commands->ClearRenderTargetView(
                RenderTargetView: rtv,
                ColorRGBA: red,
                NumRects: 1,
                pRects: &excluded);

            TransitionHostResource(
                list: utility.List,
                resource: depth,
                before: depthWrite,
                after: common);

            TransitionHostResource(
                list: utility.List,
                resource: depth,
                before: common,
                after: shaderRead,
                subresource: StencilPlaneViewPolicy.Plane);

            TransitionHostResource(
                list: utility.List,
                resource: color,
                before: renderTarget,
                after: unordered);

            commands->SetDescriptorHeaps(
                NumDescriptorHeaps: 1,
                ppDescriptorHeaps: &heap);

            commands->SetComputeRootSignature(pRootSignature: (ID3D12RootSignature*)root);
            commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)pipeline);
            var address = ((ID3D12Resource*)utility.Upload)->GetGPUVirtualAddress();

            commands->SetComputeRootConstantBufferView(
                RootParameterIndex: 0,
                BufferLocation: address);

            commands->SetComputeRootConstantBufferView(
                RootParameterIndex: 1,
                BufferLocation: address);

            commands->SetComputeRootDescriptorTable(
                RootParameterIndex: 2,
                BaseDescriptor: heap->GetGPUDescriptorHandleForHeapStart());

            commands->Dispatch(
                ThreadGroupCountX: extent / 8,
                ThreadGroupCountY: extent / 8,
                ThreadGroupCountZ: 1);

            TransitionHostResource(
                list: utility.List,
                resource: color,
                before: unordered,
                after: CopySource);

            TransitionHostResource(
                list: utility.List,
                resource: depth,
                before: shaderRead,
                after: common,
                subresource: StencilPlaneViewPolicy.Plane);

            RecordHostTextureTransfer(
                list: utility.List,
                texture: color,
                buffer: readback,
                bufferBytes: byteCount,
                footprint: new HostTextureTransferFootprint(
                    Subresource: 0,
                    Format: colorFormat,
                    Width: extent,
                    Height: extent,
                    RowPitch: rowPitch,
                    Offset: 0),
                upload: false);

            TransitionHostResource(
                list: utility.List,
                resource: color,
                before: CopySource,
                after: common);

            utility.SubmitAndWait(queue: queue);

            var pixels = ReadRasterPixels(
                readback: readback,
                width: extent,
                height: extent,
                pitch: (int)rowPitch);

            var stencil = new byte[extent * extent];
            var colors = new Vector4[stencil.Length];

            Array.Fill(
                array: colors,
                value: new Vector4(
                    x: 0,
                    y: 1,
                    z: 0,
                    w: 1));

            stencil[4 * extent + 5] = stencil[5 * extent + 4] = stencil[extent] = 2;

            colors[4 * extent + 5] = colors[extent] = new Vector4(
                x: 1,
                y: 0,
                z: 0,
                w: 1);

            colors[5 * extent + 4] = new Vector4(
                x: 0,
                y: 0,
                z: 1,
                w: 1);

            if (pixels.Length != extent * extent * 4)
            {
                throw new InvalidOperationException(message: "R21 dilation readback size differs.");
            }

            for (var y = 0; y < extent; y++)
            {
                for (var x = 0; x < extent; x++)
                {
                    var i = y * extent + x;

                    var expected = StencilMaskedDilationCompiler.TryEvaluatePixel(
                        stencil: stencil,
                        colors: colors,
                        extent: extent,
                        x: x,
                        y: y,
                        bit: 1,
                        output: out var value)
                        ? value
                        : colors[i];

                    for (var component = 0; component < 4; component++)
                    {
                        var target = (int)MathF.Round(x: expected[index: component] * 255);

                        if (Math.Abs(value: pixels[4 * i + component] - target) > 1)
                        {
                            throw new InvalidOperationException(
                                message: $"R21 dilation GPU pixel ({x},{y}) channel {component} differs.");
                        }
                    }
                }
            }

            Console.WriteLine(
                value:
                "[graphics-probe] R21 stencil-plane SRV, RGBA8 typed UAV and dilation all-pixel GPU readback passed.");
        }
        finally
        {
            foreach (var value in new[] { readback, color, depth, dsvHeap, rtvHeap, pipeline, root })
            {
                ReleaseHostObject(value: value);
            }
        }
    }
}
