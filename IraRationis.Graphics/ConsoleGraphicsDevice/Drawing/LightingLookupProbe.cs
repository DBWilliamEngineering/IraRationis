/*
 * @file LightingLookupProbe.cs
 * @description GPU numerical smoke test for the procedural lighting lookup candidate.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Buffers.Binary;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyLightingLookupGpu(nint queue)
    {
        if (!LightingLookupEnabled)
        {
            return;
        }

        // Authored fixed state. This is a numerical test, not a guest ABI replay.
        var state = CreateEntityMaskHostState(null);
        var targets = new D3D12_RT_FORMAT_ARRAY { NumRenderTargets = 1 };
        targets.RTFormats[0] = (DXGI_FORMAT)LightingLookupFormat;
        var depth = new D3D12_DEPTH_STENCIL_DESC1
        {
            DepthFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_ALWAYS,
            FrontFace = state.DepthStencilState.FrontFace,
            BackFace = state.DepthStencilState.BackFace
        };
        var metadata = new GraphicsPipelineMetadata(0, [],
        [
            CreateVertexFetchProbeRecord(8, state.BlendState),
            CreateVertexFetchProbeRecord(9, uint.MaxValue),
            CreateVertexFetchProbeRecord(10, state.RasterizerState),
            CreateVertexFetchProbeRecord(14, D3D12_PRIMITIVE_TOPOLOGY_TYPE.D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE),
            CreateVertexFetchProbeRecord(15, targets),
            CreateVertexFetchProbeRecord(16, DXGI_FORMAT.DXGI_FORMAT_UNKNOWN),
            CreateVertexFetchProbeRecord(17, new DXGI_SAMPLE_DESC { Count = 1 }),
            CreateVertexFetchProbeRecord(21, depth)
        ], true, true);
        var pipeline = CreateLightingLookupPipeline(metadata);
        nint texture = 0, readback = 0, heap = 0;
        const uint extent = 2;
        const uint pitch = 256;
        const int bytes = (int)(pitch * extent);

        try
        {
            RequireHostObject(pipeline.Root, "lighting lookup probe root");
            RequireHostObject(pipeline.Pipeline, "lighting lookup probe PSO");
            var description = RasterTexture((int)extent, (int)extent, 1);
            description.Format = LightingLookupFormat;
            CheckHostResult(CreateHostResource(description, 1, 0, &texture), "lighting lookup probe texture");
            CheckHostResult(CreateHostResource(HostBufferDescription(bytes), 3, CopyDestination, &readback),
                "lighting lookup probe readback");
            heap = CreateEntityMaskProbeHeap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1);
            var rtv = ((ID3D12DescriptorHeap*)heap)->GetCPUDescriptorHandleForHeapStart();
            _host->CreateRenderTargetView((ID3D12Resource*)texture, null, rtv);

            using var utility = AcquireUtilityContext(0, 0);
            var commands = (ID3D12GraphicsCommandList*)utility.List;
            var viewport = new D3D12_VIEWPORT { Width = extent, Height = extent, MaxDepth = 1 };
            var scissor = new RECT { right = (int)extent, bottom = (int)extent };
            commands->SetGraphicsRootSignature((ID3D12RootSignature*)pipeline.Root);
            commands->SetPipelineState((ID3D12PipelineState*)pipeline.Pipeline);
            commands->IASetPrimitiveTopology((D3D_PRIMITIVE_TOPOLOGY)4);
            commands->RSSetViewports(1, &viewport);
            commands->RSSetScissorRects(1, &scissor);
            Span<ColorPassAttachment> attachment = [new ColorPassAttachment(0, texture, rtv.ptr, 0, true)];
            BindColorPassAttachments(utility.List, attachment, null);
            commands->DrawInstanced(3, 1, 0, 0);
            commands->OMSetRenderTargets(0, null, false, null);
            TransitionHostResource(utility.List, texture, ColorPassTargetState, CopySource, 0);
            RecordHostTextureTransfer(utility.List, texture, readback, bytes,
                new HostTextureTransferFootprint(0, LightingLookupFormat, extent, extent, pitch, 0), false);
            utility.SubmitAndWait(queue);

            // Double precision CPU reconstruction, not a captured Scarlett golden image.
            ReadOnlySpan<float> expected =
            [
                0.20335375f, 0.95626607f, 0.73806336f, 0.24369378f,
                0.00149129f, 0.99322725f, 0.93678794f, 0.00947569f,
                0.02800160f, 0.74441486f, 0.79462668f, 0.48139997f,
                0.00163805f, 0.63337793f, 0.80813791f, 0.18425175f
            ];
            var resource = (ID3D12Resource*)readback;
            var range = new D3D12_RANGE { End = bytes };
            void* mapped = null;
            CheckHostResult(resource->Map(0, &range, &mapped), "lighting lookup probe map");

            try
            {
                if (mapped == null)
                {
                    throw new InvalidOperationException("Lighting lookup readback map is null.");
                }

                for (var y = 0; y < (int)extent; y++)
                {
                    var row = new ReadOnlySpan<byte>((byte*)mapped + y * (int)pitch, (int)extent * 8);

                    for (var channel = 0; channel < (int)extent * 4; channel++)
                    {
                        var actual = (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(row[(channel * 2)..]));
                        var reference = expected[y * (int)extent * 4 + channel];
                        var tolerance = Math.Max(0.0004f, reference * 0.015f);

                        if (!float.IsFinite(actual) || Math.Abs(actual - reference) > tolerance)
                        {
                            throw new InvalidOperationException($"Lighting lookup GPU mismatch: row={y}; channel={channel}; actual={actual}; CPU={reference}.");
                        }
                    }
                }
            }
            finally
            {
                var noWrite = default(D3D12_RANGE);
                resource->Unmap(0, &noWrite);
            }

            Console.WriteLine("[graphics-probe] Lighting lookup four-channel GPU readback matches CPU reconstruction (diagnostic only).");
        }
        finally
        {
            ReleaseHostObject(heap);
            ReleaseHostObject(readback);
            ReleaseHostObject(texture);
            ReleaseHostObject(pipeline.Pipeline);
            ReleaseHostObject(pipeline.Root);
        }
    }
}
