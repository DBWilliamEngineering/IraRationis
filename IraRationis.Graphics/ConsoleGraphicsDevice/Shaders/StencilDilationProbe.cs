// SPDX-License-Identifier: GPL-3.0-or-later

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
    private static void VerifyStencilDilationGpu(nint queue)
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
        var required = D3D12_FORMAT_SUPPORT2.D3D12_FORMAT_SUPPORT2_UAV_TYPED_LOAD |
                       D3D12_FORMAT_SUPPORT2.D3D12_FORMAT_SUPPORT2_UAV_TYPED_STORE;

        if ((int)_host->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_FORMAT_SUPPORT, &feature,
                (uint)sizeof(D3D12_FEATURE_DATA_FORMAT_SUPPORT)) < 0 || (feature.Support2 & required) != required)
        {
            Console.WriteLine("[graphics-probe] R21 RGBA8 typed UAV load/store unavailable; dilation probe skipped.");

            return;
        }

        var stencilFeature = new D3D12_FEATURE_DATA_FORMAT_SUPPORT
            { Format = (DXGI_FORMAT)StencilPlaneViewPolicy.Format };

        if ((int)_host->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_FORMAT_SUPPORT, &stencilFeature,
                (uint)sizeof(D3D12_FEATURE_DATA_FORMAT_SUPPORT)) < 0 ||
            (stencilFeature.Support1 & D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_LOAD) == 0)
        {
            Console.WriteLine("[graphics-probe] R21 stencil shader load unavailable; dilation probe skipped.");

            return;
        }

        nint depth = 0, color = 0, readback = 0, dsvHeap = 0, rtvHeap = 0, root = 0, pipeline = 0;

        try
        {
            var code = CompileHostShader(StencilMaskedDilationCompiler.HostSource, "cs_5_1", Console.Out)
                       ?? throw new InvalidOperationException("R21 stencil dilation shader compilation failed.");
            var rootBytes = SerializeColorLutRoot()
                            ?? throw new InvalidOperationException("R21 stencil dilation root serialization failed.");
            var rootId = RootSignatureId;
            var pipelineId = PipelineId;
            void* native = null;

            fixed (byte* bytes = rootBytes)
            {
                var hr = (int)_host->CreateRootSignature(0, bytes, (nuint)rootBytes.Length, &rootId, &native);
                root = (nint)native;
                CheckHostResult(hr, "R21 dilation root");
            }

            RequireHostObject(root, "R21 dilation root");
            native = null;

            fixed (byte* shader = code)
            {
                var description = new D3D12_COMPUTE_PIPELINE_STATE_DESC
                {
                    pRootSignature = (ID3D12RootSignature*)root,
                    CS = new D3D12_SHADER_BYTECODE { pShaderBytecode = shader, BytecodeLength = (nuint)code.Length }
                };
                var hr = (int)_host->CreateComputePipelineState(&description, &pipelineId, &native);
                pipeline = (nint)native;
                CheckHostResult(hr, "R21 dilation PSO");
            }

            RequireHostObject(pipeline, "R21 dilation PSO");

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
            CheckHostResult(CreateHostResource(depthDescription, 1, common, &depth), "R21 depth-stencil");
            CheckHostResult(CreateHostResource(colorDescription, 1, common, &color), "R21 color UAV");
            CheckHostResult(CreateHostResource(HostBufferDescription(byteCount), 3, CopyDestination, &readback),
                "R21 dilation readback");
            RequireHostObject(depth, "R21 depth-stencil");
            RequireHostObject(color, "R21 color UAV");
            RequireHostObject(readback, "R21 dilation readback");
            dsvHeap = CreateEntityMaskProbeHeap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_DSV, 1);
            rtvHeap = CreateEntityMaskProbeHeap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1);
            var dsv = ((ID3D12DescriptorHeap*)dsvHeap)->GetCPUDescriptorHandleForHeapStart();
            var rtv = ((ID3D12DescriptorHeap*)rtvHeap)->GetCPUDescriptorHandleForHeapStart();
            var depthView = new D3D12_DEPTH_STENCIL_VIEW_DESC
            {
                Format = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT_S8X24_UINT,
                ViewDimension = D3D12_DSV_DIMENSION.D3D12_DSV_DIMENSION_TEXTURE2D
            };
            _host->CreateDepthStencilView((ID3D12Resource*)depth, &depthView, dsv);
            _host->CreateRenderTargetView((ID3D12Resource*)color, null, rtv);

            using var utility = AcquireUtilityContext(256, 2);
            Span<byte> parameters = stackalloc byte[256];
            parameters.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(parameters, extent);
            BinaryPrimitives.WriteUInt32LittleEndian(parameters[4..], 1);
            MapPlanarColorUpload(utility.Upload, parameters);
            var heap = (ID3D12DescriptorHeap*)utility.Heap;
            var cpu = heap->GetCPUDescriptorHandleForHeapStart();
            var srv = StencilPlaneViewPolicy.CreateHostView();
            _host->CreateShaderResourceView((ID3D12Resource*)depth, &srv, cpu);
            cpu.ptr += _host->GetDescriptorHandleIncrementSize(0);
            var uav = new D3D12_UNORDERED_ACCESS_VIEW_DESC
            {
                Format = (DXGI_FORMAT)colorFormat,
                ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D
            };
            _host->CreateUnorderedAccessView((ID3D12Resource*)color, null, &uav, cpu);

            var commands = (ID3D12GraphicsCommandList*)utility.List;
            TransitionHostResource(utility.List, depth, common, depthWrite);
            TransitionHostResource(utility.List, color, common, renderTarget);
            var both = D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_DEPTH | D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_STENCIL;
            var stencilOnly = D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_STENCIL;
            commands->ClearDepthStencilView(dsv, both, 0.5f, 0, 0, null);
            var baseColor = stackalloc float[] { 0, 1, 0, 1 };
            var red = stackalloc float[] { 1, 0, 0, 1 };
            var blue = stackalloc float[] { 0, 0, 1, 1 };
            commands->ClearRenderTargetView(rtv, baseColor, 0, null);
            var first = new RECT { left = 5, top = 4, right = 6, bottom = 5 };
            var second = new RECT { left = 4, top = 5, right = 5, bottom = 6 };
            var excluded = new RECT { left = 0, top = 1, right = 1, bottom = 2 };
            commands->ClearDepthStencilView(dsv, stencilOnly, 0.5f, 2, 1, &first);
            commands->ClearDepthStencilView(dsv, stencilOnly, 0.5f, 2, 1, &second);
            commands->ClearDepthStencilView(dsv, stencilOnly, 0.5f, 2, 1, &excluded);
            commands->ClearRenderTargetView(rtv, red, 1, &first);
            commands->ClearRenderTargetView(rtv, blue, 1, &second);
            commands->ClearRenderTargetView(rtv, red, 1, &excluded);
            TransitionHostResource(utility.List, depth, depthWrite, common);
            TransitionHostResource(utility.List, depth, common, shaderRead, StencilPlaneViewPolicy.Plane);
            TransitionHostResource(utility.List, color, renderTarget, unordered);
            commands->SetDescriptorHeaps(1, &heap);
            commands->SetComputeRootSignature((ID3D12RootSignature*)root);
            commands->SetPipelineState((ID3D12PipelineState*)pipeline);
            var address = ((ID3D12Resource*)utility.Upload)->GetGPUVirtualAddress();
            commands->SetComputeRootConstantBufferView(0, address);
            commands->SetComputeRootConstantBufferView(1, address);
            commands->SetComputeRootDescriptorTable(2, heap->GetGPUDescriptorHandleForHeapStart());
            commands->Dispatch(extent / 8, extent / 8, 1);
            TransitionHostResource(utility.List, color, unordered, CopySource);
            TransitionHostResource(utility.List, depth, shaderRead, common, StencilPlaneViewPolicy.Plane);
            RecordHostTextureTransfer(utility.List, color, readback, byteCount,
                new HostTextureTransferFootprint(0, colorFormat, extent, extent, rowPitch, 0), false);
            TransitionHostResource(utility.List, color, CopySource, common);
            utility.SubmitAndWait(queue);

            var pixels = ReadRasterPixels(readback, extent, extent, (int)rowPitch);
            var stencil = new byte[extent * extent];
            var colors = new Vector4[stencil.Length];
            Array.Fill(colors, new Vector4(0, 1, 0, 1));
            stencil[4 * extent + 5] = stencil[5 * extent + 4] = stencil[extent] = 2;
            colors[4 * extent + 5] = colors[extent] = new Vector4(1, 0, 0, 1);
            colors[5 * extent + 4] = new Vector4(0, 0, 1, 1);

            if (pixels.Length != extent * extent * 4)
            {
                throw new InvalidOperationException("R21 dilation readback size differs.");
            }

            for (var y = 0; y < extent; y++)
            {
                for (var x = 0; x < extent; x++)
                {
                    var i = y * extent + x;
                    var expected = StencilMaskedDilationCompiler.TryEvaluatePixel(stencil, colors, extent, x, y, 1,
                        out var value)
                        ? value
                        : colors[i];

                    for (var component = 0; component < 4; component++)
                    {
                        var target = (int)MathF.Round(expected[component] * 255);

                        if (Math.Abs(pixels[4 * i + component] - target) > 1)
                        {
                            throw new InvalidOperationException(
                                $"R21 dilation GPU pixel ({x},{y}) channel {component} differs.");
                        }
                    }
                }
            }

            Console.WriteLine(
                "[graphics-probe] R21 stencil-plane SRV, RGBA8 typed UAV and dilation all-pixel GPU readback passed.");
        }
        finally
        {
            foreach (var value in new[] { readback, color, depth, dsvHeap, rtvHeap, pipeline, root })
            {
                ReleaseHostObject(value);
            }
        }
    }
}
