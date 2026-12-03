/*
 * @file SparseColorPassProbe.cs
 * @description Verifies sparse render target slots, the selected mip, and writer publication.
 * @author Damon William
 * @date 2026-11-29
 */

using System.Buffers.Binary;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int SparseColorProbeTargetCount = 3;
    private const int SparseColorProbeMipCount = 2;
    private const int SparseColorProbeBaseMip = 0;
    private const int SparseColorProbeDrawMip = 1;
    private const int SparseColorProbeBaseExtent = 4;
    private const int SparseColorProbeDrawExtent = SparseColorProbeBaseExtent >> SparseColorProbeDrawMip;
    private const int SparseColorProbeRedSlot = 0;
    private const int SparseColorProbeGreenSlot = 2;
    private const uint SparseColorProbeWritableSlots = (1U << SparseColorProbeRedSlot) |
                                                       (1U << SparseColorProbeGreenSlot);
    private const DXGI_FORMAT SparseColorProbeFormat = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;
    private const string SparseColorProbeVertexShader = """
                                                        float4 main(uint vertex : SV_VertexID) : SV_Position
                                                        {
                                                            float2 corner = float2((vertex << 1) & 2, vertex & 2);
                                                            return float4(corner * float2(2, -2) + float2(-1, 1), 0, 1);
                                                        }
                                                        """;
    private const string SparseColorProbePixelShader = """
                                                       struct Color
                                                       {
                                                           float4 red : SV_Target0;
                                                           float4 green : SV_Target2;
                                                       };

                                                       Color main()
                                                       {
                                                           Color result;
                                                           result.red = float4(1, 0, 0, 1);
                                                           result.green = float4(0, 1, 0, 1);
                                                           return result;
                                                       }
                                                       """;

    private static void VerifySparseColorPassGpu(nint queue, nint allocator)
    {
        VerifySparseColorPassGpu(queue, allocator, false);
        VerifySparseColorPassGpu(queue, allocator, true);
    }

    private static void VerifySparseColorPassGpu(nint queue, nint allocator, bool bindTypedNull)
    {
        var textures = new nint[SparseColorProbeTargetCount];
        var attachmentCount = SparseColorProbeTargetCount * SparseColorProbeMipCount;
        var footprints = stackalloc D3D12_PLACED_SUBRESOURCE_FOOTPRINT[attachmentCount];
        nint guestList = 0;
        nint root = 0;
        nint pipeline = 0;
        nint readback = 0;

        try
        {
            var listId = HostListId;
            var direct = (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT;

            CheckHostResult(NewList(0, direct, allocator, 0, &listId, &guestList), "sparse color probe guest list");
            RequireHostObject(guestList, "sparse color probe guest list");

            CreateSparseColorProbePipeline(out root, out pipeline);

            var textureDescription = RasterTexture(SparseColorProbeBaseExtent, SparseColorProbeBaseExtent,
                (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET);

            textureDescription.MipLevels = SparseColorProbeMipCount;

            for (var slot = 0; slot < textures.Length; slot++)
            {
                textures[slot] = CreateTransferProbeResource(textureDescription);
            }

            var state = StateFor(guestList);
            var hostList = Host(guestList);
            Span<ColorPassAttachment> baseAttachments = stackalloc ColorPassAttachment[SparseColorProbeTargetCount];
            Span<ColorPassAttachment> drawAttachments = stackalloc ColorPassAttachment[SparseColorProbeTargetCount];
            Span<ColorPassAttachment> drawBindings = stackalloc ColorPassAttachment[SparseColorProbeTargetCount];

            ResolveSparseColorProbeMip(guestList, textures, SparseColorProbeBaseMip, baseAttachments);
            ResolveSparseColorProbeMip(guestList, textures, SparseColorProbeDrawMip, drawAttachments);

            if (bindTypedNull)
            {
                ResolveSparseColorProbeMip(guestList, textures, SparseColorProbeDrawMip, drawBindings,
                    SparseColorProbeWritableSlots);
            }
            else
            {
                drawAttachments.CopyTo(drawBindings);
            }

            RecordSparseColorProbeDraw(hostList, state, baseAttachments, drawAttachments, drawBindings, root, pipeline,
                bindTypedNull);

            var bytes = GetSparseColorProbeFootprints(drawAttachments, footprints);

            CheckHostResult(CreateHostResource(HostBufferDescription(bytes),
                    (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK, CopyDestination, &readback),
                "sparse color probe readback");
            RequireHostObject(readback, "sparse color probe readback");

            for (var slot = 0; slot < textures.Length; slot++)
            {
                var host = drawAttachments[slot].Host;

                TransitionHostResource(hostList, host, ColorPassCommonState, CopySource);

                for (var mip = 0; mip < SparseColorProbeMipCount; mip++)
                {
                    CopyEntityMaskProbePlane((ID3D12GraphicsCommandList*)hostList, host, (uint)mip, readback,
                        footprints[slot * SparseColorProbeMipCount + mip]);
                }
            }

            VerifySparseColorProbeWriters(textures, 0);

            delegate* unmanaged[Stdcall]<nint, int> close = &CloseList;

            CheckHostResult(close(guestList), "close sparse color probe guest list");
            SubmitWithCommandMemory(queue, guestList, hostList);
            WaitForHostCompletion(queue);
            VerifySparseColorProbeWriters(textures, queue);
            VerifySparseColorProbePixels(readback, bytes, footprints);

            if (bindTypedNull)
            {
                Console.WriteLine(
                    "[graphics-probe] Typed null RTV preserved the sparse color slot and writer publication.");
            }
            else
            {
                VerifySampledTextureReadinessProbe(textures, queue);
                Console.WriteLine(
                    "[graphics-probe] Sparse MRT mip selection, pixels, and writer publication passed GPU readback.");
            }
        }
        finally
        {
            ReleaseProbe(ref guestList);

            for (var slot = 0; slot < textures.Length; slot++)
            {
                ReleaseProbe(ref textures[slot]);
            }

            ReleaseHostObject(readback);
            ReleaseHostObject(pipeline);
            ReleaseHostObject(root);
        }
    }

    private static void ResolveSparseColorProbeMip(nint list, ReadOnlySpan<nint> textures, uint mip,
        Span<ColorPassAttachment> attachments, uint? writableSlots = null)
    {
        const uint heapKind = (uint)D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
        const int viewWordCount = 6;
        var stride = (int)DescriptorStride(heapKind);
        var storage = stackalloc byte[checked(textures.Length * stride)];
        var description = stackalloc uint[viewWordCount]
        {
            (uint)SparseColorProbeFormat,
            (uint)D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2D,
            mip, 0, 0, 0
        };
        Span<ulong> handles = stackalloc ulong[textures.Length];
        Span<DXGI_FORMAT> formats = stackalloc DXGI_FORMAT[textures.Length];

        formats.Fill(SparseColorProbeFormat);

        for (var slot = 0; slot < textures.Length; slot++)
        {
            if (writableSlots.HasValue && (writableSlots.Value & (1U << slot)) == 0)
            {
                handles[slot] = 0;

                continue;
            }

            var handle = (ulong)(nuint)(storage + stride * slot);

            RecordDescriptor(ColorPassDescriptorKind, heapKind, handle, textures[slot], 0, description, viewWordCount);

            handles[slot] = handle;
        }

        var extent = SparseColorProbeBaseExtent >> (int)mip;

        if (!TryResolveColorPassAttachments(list, handles, formats, (ulong)extent, (uint)extent, 0, 0, attachments,
                true, writableSlots))
        {
            throw new InvalidOperationException($"Sparse color probe RTVs refused mip {mip}.");
        }

        for (var slot = 0; slot < attachments.Length; slot++)
        {
            if (writableSlots.HasValue && (writableSlots.Value & (1U << slot)) == 0)
            {
                if (attachments[slot] is not { Host: 0, Resource: 0, Descriptor: not 0 })
                {
                    throw new InvalidOperationException($"Sparse color probe slot {slot} was not a typed null view.");
                }

                continue;
            }

            if (attachments[slot].Subresource != mip)
            {
                throw new InvalidOperationException($"Sparse color probe slot {slot} retained the wrong mip.");
            }
        }
    }

    private static void RecordSparseColorProbeDraw(nint list, RecordedCommandState state,
        ReadOnlySpan<ColorPassAttachment> baseAttachments, ReadOnlySpan<ColorPassAttachment> drawAttachments,
        ReadOnlySpan<ColorPassAttachment> drawBindings, nint root, nint pipeline, bool bindTypedNull)
    {
        var commands = (ID3D12GraphicsCommandList*)list;
        var baseColor = stackalloc float[] { 1, 1, 0, 1 };
        var drawColor = stackalloc float[] { 0, 0, 1, 1 };

        ClearSparseColorProbeMip(list, state, baseAttachments, baseColor);
        ClearSparseColorProbeMip(list, state, drawAttachments, drawColor);

        var viewport = new D3D12_VIEWPORT
            { Width = SparseColorProbeDrawExtent, Height = SparseColorProbeDrawExtent, MaxDepth = 1 };
        var scissor = new RECT { right = SparseColorProbeDrawExtent, bottom = SparseColorProbeDrawExtent };

        commands->SetGraphicsRootSignature((ID3D12RootSignature*)root);
        commands->SetPipelineState((ID3D12PipelineState*)pipeline);
        commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        commands->RSSetViewports(1, &viewport);
        commands->RSSetScissorRects(1, &scissor);

        BindColorPassAttachments(list, drawBindings, null);
        commands->DrawInstanced(3, 1, 0, 0);

        // Include the hole in the publish request to verify that null attachments cannot become writers.
        var requestedWrites = bindTypedNull ? (1U << SparseColorProbeTargetCount) - 1 : SparseColorProbeWritableSlots;

        FinishColorPassAttachments(list, state, drawBindings, requestedWrites);
    }

    private static void ClearSparseColorProbeMip(nint list, RecordedCommandState state,
        ReadOnlySpan<ColorPassAttachment> attachments, float* color)
    {
        BindColorPassAttachments(list, attachments, null);

        foreach (var attachment in attachments)
        {
            ((ID3D12GraphicsCommandList*)list)->ClearRenderTargetView(
                new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = attachment.Descriptor }, color, 0, null);
        }

        // Sentinel setup initializes host storage. Only the test draw publishes guest writers.
        FinishColorPassAttachments(list, state, attachments, 0);
    }

    private static ulong GetSparseColorProbeFootprints(ReadOnlySpan<ColorPassAttachment> attachments,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT* footprints)
    {
        const ulong alignment = D3D12.D3D12_TEXTURE_DATA_PLACEMENT_ALIGNMENT;
        const int channels = 4;
        var end = 0UL;

        for (var slot = 0; slot < attachments.Length; slot++)
        {
            var description = ((ID3D12Resource*)attachments[slot].Host)->GetDesc();

            for (var mip = 0; mip < SparseColorProbeMipCount; mip++)
            {
                var footprint = footprints + slot * SparseColorProbeMipCount + mip;
                var extent = SparseColorProbeBaseExtent >> mip;
                ulong rowBytes = 0;

                _host->GetCopyableFootprints(&description, (uint)mip, 1, end, footprint, null, &rowBytes, null);

                if (footprint->Offset != end || footprint->Footprint.Width != extent ||
                    footprint->Footprint.Height != extent || rowBytes != (ulong)(extent * channels) ||
                    footprint->Footprint.RowPitch < rowBytes)
                {
                    throw new InvalidOperationException(
                        $"Sparse color probe footprint differs for slot {slot}, mip {mip}.");
                }

                var rangeEnd = end + (ulong)footprint->Footprint.RowPitch * (uint)extent;

                end = (rangeEnd + alignment - 1) & ~(alignment - 1);
            }
        }

        return end;
    }

    private static void VerifySparseColorProbeWriters(ReadOnlySpan<nint> textures, nint queue)
    {
        for (var slot = 0; slot < textures.Length; slot++)
        {
            var expectedMipWriter = (SparseColorProbeWritableSlots & (1U << slot)) != 0 ? queue : 0;
            var texture = textures[slot];

            if (GetResourceWriterQueue(texture) != 0 || GetColorSubresourceWriter(texture, SparseColorProbeBaseMip) != 0
                                                     ||
                                                     GetColorSubresourceWriter(texture, SparseColorProbeDrawMip)
                                                     != expectedMipWriter)
            {
                throw new InvalidOperationException($"Sparse color probe published the wrong writer for RTV {slot}.");
            }
        }
    }

    private static void VerifySampledTextureReadinessProbe(ReadOnlySpan<nint> textures, nint queue)
    {
        var resource = (ResourceObject*)textures[SparseColorProbeRedSlot];
        var view = new byte[40];
        BinaryPrimitives.WriteUInt32LittleEndian(view, (uint)SparseColorProbeFormat);
        BinaryPrimitives.WriteUInt32LittleEndian(view.AsSpan(4), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(view.AsSpan(8), 5768);
        BinaryPrimitives.WriteUInt32LittleEndian(view.AsSpan(16), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(view.AsSpan(20), 1);
        var source = new TextureSource(0, 0, 18,
            (nint)resource, resource->Generation, view);
        var binding = new PlanarColorTextureBinding(source, resource->HostResource);

        if (GetSampledTextureReadiness(binding, queue) != SampledTextureReadiness.Ready ||
            GetSampledTextureReadiness(binding, queue ^ 1) != SampledTextureReadiness.ForeignQueue)
        {
            throw new InvalidOperationException("Selected mip writer is not visible to the correct sampling queue.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(view.AsSpan(16), 0);

        if (GetSampledTextureReadiness(binding, queue) != SampledTextureReadiness.Missing)
        {
            throw new InvalidOperationException("Unpublished mip was accepted as initialized.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(view.AsSpan(20), 2);

        if (GetSampledTextureReadiness(binding, queue) != SampledTextureReadiness.Partial ||
            GetSampledTextureReadiness(binding with { Source = source with { Generation = source.Generation + 1 } },
                queue)
            != SampledTextureReadiness.Invalid)
        {
            throw new InvalidOperationException("Partial or stale texture view readiness contract failed.");
        }

        Console.WriteLine(
            "[graphics-probe] Selected-mip sampling readiness passed against GPU MRT writer publication.");
    }

    private static void VerifySparseColorProbePixels(nint readback, ulong bytes,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT* footprints)
    {
        const int channels = 4;
        var resource = (ID3D12Resource*)readback;
        var read = new D3D12_RANGE { End = checked((nuint)bytes) };
        void* mapped = null;

        CheckHostResult(resource->Map(0, &read, &mapped), "sparse color probe readback map");

        try
        {
            if (mapped == null)
            {
                throw new InvalidOperationException("Sparse color probe readback mapping is null.");
            }

            for (var slot = 0; slot < SparseColorProbeTargetCount; slot++)
            {
                for (var mip = 0; mip < SparseColorProbeMipCount; mip++)
                {
                    ReadOnlySpan<byte> expected = (slot, mip) switch
                    {
                        (_, SparseColorProbeBaseMip) => [255, 255, 0, 255],
                        (SparseColorProbeRedSlot, _) => [255, 0, 0, 255],
                        (SparseColorProbeGreenSlot, _) => [0, 255, 0, 255],
                        _ => [0, 0, 255, 255]
                    };
                    var footprint = footprints[slot * SparseColorProbeMipCount + mip];
                    var extent = SparseColorProbeBaseExtent >> mip;

                    for (var row = 0; row < extent; row++)
                    {
                        var pixels = EntityMaskProbeReadbackRow((byte*)mapped, footprint, row);

                        for (var column = 0; column < extent; column++)
                        {
                            if (!new ReadOnlySpan<byte>(pixels + column * channels, channels).SequenceEqual(expected))
                            {
                                throw new InvalidOperationException(
                                    $"Sparse color probe pixel ({column}, {row}) differs for RTV {slot}, mip {mip}.");
                            }
                        }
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

    private static void CreateSparseColorProbePipeline(out nint root, out nint pipeline)
    {
        var vertex = CompileHostShader(SparseColorProbeVertexShader, "vs_5_1", Console.Error)
                     ?? throw new InvalidOperationException("Sparse color probe vertex shader compilation failed.");
        var pixel = CompileHostShader(SparseColorProbePixelShader, "ps_5_1", Console.Error)
                    ?? throw new InvalidOperationException("Sparse color probe pixel shader compilation failed.");
        var signature = new D3D12_VERSIONED_ROOT_SIGNATURE_DESC
            { Version = D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1_1 };
        nint blob = 0;
        nint errors = 0;
        void* nativeRoot = null;
        void* nativePipeline = null;

        try
        {
            CheckHostResult(SerializeWorkbenchRoot(&signature, &blob, &errors),
                "sparse color probe root serialization");
            RequireHostObject(blob, "sparse color probe serialized root");

            var bytes = ReadShaderBlob(blob, MaximumRootSignatureBytes);
            var rootId = RootSignatureId;

            fixed (byte* pointer = bytes)
            {
                CheckHostResult(CreateWorkbenchRootSignature(0, pointer, (nuint)bytes.Length, &rootId, &nativeRoot),
                    "sparse color probe root");
            }

            RequireHostObject((nint)nativeRoot, "sparse color probe root");

            fixed (byte* vertexBytes = vertex)
            fixed (byte* pixelBytes = pixel)
            {
                var state = CreateEntityMaskHostState((ID3D12RootSignature*)nativeRoot);
                var pipelineId = PipelineId;

                state.VS = new D3D12_SHADER_BYTECODE
                    { pShaderBytecode = vertexBytes, BytecodeLength = (nuint)vertex.Length };
                state.PS = new D3D12_SHADER_BYTECODE
                    { pShaderBytecode = pixelBytes, BytecodeLength = (nuint)pixel.Length };
                state.DSVFormat = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN;
                state.DepthStencilState.DepthEnable = false;
                state.DepthStencilState.DepthWriteMask = D3D12_DEPTH_WRITE_MASK.D3D12_DEPTH_WRITE_MASK_ZERO;
                state.DepthStencilState.StencilEnable = false;
                state.NumRenderTargets = SparseColorProbeTargetCount;
                state.BlendState.IndependentBlendEnable = true;

                for (var slot = 0; slot < SparseColorProbeTargetCount; slot++)
                {
                    state.RTVFormats[slot] = SparseColorProbeFormat;
                    state.BlendState.RenderTarget[slot].RenderTargetWriteMask =
                        (SparseColorProbeWritableSlots & (1U << slot)) != 0
                            ? (byte)D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_ALL
                            : (byte)0;
                }

                CheckHostResult(CreateWorkbenchGraphicsPipeline(&state, &pipelineId, &nativePipeline),
                    "sparse color probe pipeline");
            }

            RequireHostObject((nint)nativePipeline, "sparse color probe pipeline");

            root = (nint)nativeRoot;
            pipeline = (nint)nativePipeline;
            nativeRoot = nativePipeline = null;
        }
        finally
        {
            ReleaseHostObject((nint)nativePipeline);
            ReleaseHostObject((nint)nativeRoot);
            ReleaseHostObject(errors);
            ReleaseHostObject(blob);
        }
    }
}
