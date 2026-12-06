// /*
//  * @file SparseColorPassProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\SparseColorPassProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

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

    private const uint SparseColorProbeWritableSlots
        = (1U << SparseColorProbeRedSlot) | (1U << SparseColorProbeGreenSlot);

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

    private static void VerifySparseColorPassGpu(
        nint queue,
        nint allocator)
    {
        VerifySparseColorPassGpu(
            queue: queue,
            allocator: allocator,
            bindTypedNull: false);

        VerifySparseColorPassGpu(
            queue: queue,
            allocator: allocator,
            bindTypedNull: true);
    }

    private static void VerifySparseColorPassGpu(
        nint queue,
        nint allocator,
        bool bindTypedNull)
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

            CheckHostResult(
                resultCode: NewList(
                    nodes: 0,
                    kind: direct,
                    allocator: allocator,
                    pipeline: 0,
                    iid: &listId,
                    output: &guestList),
                operation: "sparse color probe guest list");

            RequireHostObject(
                value: guestList,
                name: "sparse color probe guest list");

            CreateSparseColorProbePipeline(
                root: out root,
                pipeline: out pipeline);

            var textureDescription = RasterTexture(
                width: SparseColorProbeBaseExtent,
                height: SparseColorProbeBaseExtent,
                flags: (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET);

            textureDescription.MipLevels = SparseColorProbeMipCount;

            for (var slot = 0; slot < textures.Length; slot++)
            {
                textures[slot] = CreateTransferProbeResource(description: textureDescription);
            }

            var state = StateFor(self: guestList);
            var hostList = Host(value: guestList);
            Span<ColorPassAttachment> baseAttachments = stackalloc ColorPassAttachment[SparseColorProbeTargetCount];
            Span<ColorPassAttachment> drawAttachments = stackalloc ColorPassAttachment[SparseColorProbeTargetCount];
            Span<ColorPassAttachment> drawBindings = stackalloc ColorPassAttachment[SparseColorProbeTargetCount];

            ResolveSparseColorProbeMip(
                list: guestList,
                textures: textures,
                mip: SparseColorProbeBaseMip,
                attachments: baseAttachments);

            ResolveSparseColorProbeMip(
                list: guestList,
                textures: textures,
                mip: SparseColorProbeDrawMip,
                attachments: drawAttachments);

            if (bindTypedNull)
            {
                ResolveSparseColorProbeMip(
                    list: guestList,
                    textures: textures,
                    mip: SparseColorProbeDrawMip,
                    attachments: drawBindings,
                    writableSlots: SparseColorProbeWritableSlots);
            }
            else
            {
                drawAttachments.CopyTo(destination: drawBindings);
            }

            RecordSparseColorProbeDraw(
                list: hostList,
                state: state,
                baseAttachments: baseAttachments,
                drawAttachments: drawAttachments,
                drawBindings: drawBindings,
                root: root,
                pipeline: pipeline,
                bindTypedNull: bindTypedNull);

            var bytes = GetSparseColorProbeFootprints(
                attachments: drawAttachments,
                footprints: footprints);

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: bytes),
                    heapKind: (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK,
                    state: CopyDestination,
                    output: &readback),
                operation: "sparse color probe readback");

            RequireHostObject(
                value: readback,
                name: "sparse color probe readback");

            for (var slot = 0; slot < textures.Length; slot++)
            {
                var host = drawAttachments[index: slot].Host;

                TransitionHostResource(
                    list: hostList,
                    resource: host,
                    before: ColorPassCommonState,
                    after: CopySource);

                for (var mip = 0; mip < SparseColorProbeMipCount; mip++)
                {
                    CopyEntityMaskProbePlane(
                        commands: (ID3D12GraphicsCommandList*)hostList,
                        resource: host,
                        plane: (uint)mip,
                        readback: readback,
                        footprint: footprints[slot * SparseColorProbeMipCount + mip]);
                }
            }

            VerifySparseColorProbeWriters(
                textures: textures,
                queue: 0);

            delegate* unmanaged[Stdcall]<nint, int> close = &CloseList;

            CheckHostResult(
                resultCode: close(guestList),
                operation: "close sparse color probe guest list");

            SubmitWithCommandMemory(
                queue: queue,
                list: guestList,
                hostList: hostList);

            WaitForHostCompletion(queue: queue);

            VerifySparseColorProbeWriters(
                textures: textures,
                queue: queue);

            VerifySparseColorProbePixels(
                readback: readback,
                bytes: bytes,
                footprints: footprints);

            if (bindTypedNull)
            {
                Console.WriteLine(
                    value: "[graphics-probe] Typed null RTV preserved the sparse color slot and writer publication.");
            }
            else
            {
                VerifySampledTextureReadinessProbe(
                    textures: textures,
                    queue: queue);

                Console.WriteLine(
                    value:
                    "[graphics-probe] Sparse MRT mip selection, pixels, and writer publication passed GPU readback.");
            }
        }
        finally
        {
            ReleaseProbe(value: ref guestList);

            for (var slot = 0; slot < textures.Length; slot++)
            {
                ReleaseProbe(value: ref textures[slot]);
            }

            ReleaseHostObject(value: readback);
            ReleaseHostObject(value: pipeline);
            ReleaseHostObject(value: root);
        }
    }

    private static void ResolveSparseColorProbeMip(
        nint list,
        ReadOnlySpan<nint> textures,
        uint mip,
        Span<ColorPassAttachment> attachments,
        uint? writableSlots = null)
    {
        const uint heapKind = (uint)D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
        const int viewWordCount = 6;
        var stride = (int)DescriptorStride(kind: heapKind);
        var storage = stackalloc byte[checked(textures.Length * stride)];

        var description = stackalloc uint[viewWordCount]
        {
            (uint)SparseColorProbeFormat,
            (uint)D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2D,
            mip, 0, 0, 0
        };

        Span<ulong> handles = stackalloc ulong[textures.Length];
        Span<DXGI_FORMAT> formats = stackalloc DXGI_FORMAT[textures.Length];

        formats.Fill(value: SparseColorProbeFormat);

        for (var slot = 0; slot < textures.Length; slot++)
        {
            if (writableSlots.HasValue && (writableSlots.Value & (1U << slot)) == 0)
            {
                handles[index: slot] = 0;

                continue;
            }

            var handle = (ulong)(nuint)(storage + stride * slot);

            RecordDescriptor(
                kind: ColorPassDescriptorKind,
                heapKind: heapKind,
                handle: handle,
                resource: textures[index: slot],
                counter: 0,
                description: description,
                words: viewWordCount);

            handles[index: slot] = handle;
        }

        var extent = SparseColorProbeBaseExtent >> (int)mip;

        if (!TryResolveColorPassAttachments(
                list: list,
                handles: handles,
                formats: formats,
                width: (ulong)extent,
                height: (uint)extent,
                excludedSource: 0,
                excludedDepth: 0,
                attachments: attachments,
                allowMipViews: true,
                writableSlots: writableSlots))
        {
            throw new InvalidOperationException(message: $"Sparse color probe RTVs refused mip {mip}.");
        }

        for (var slot = 0; slot < attachments.Length; slot++)
        {
            if (writableSlots.HasValue && (writableSlots.Value & (1U << slot)) == 0)
            {
                if (attachments[index: slot] is not { Host: 0, Resource: 0, Descriptor: not 0 })
                {
                    throw new InvalidOperationException(
                        message: $"Sparse color probe slot {slot} was not a typed null view.");
                }

                continue;
            }

            if (attachments[index: slot].Subresource != mip)
            {
                throw new InvalidOperationException(message: $"Sparse color probe slot {slot} retained the wrong mip.");
            }
        }
    }

    private static void RecordSparseColorProbeDraw(
        nint list,
        RecordedCommandState state,
        ReadOnlySpan<ColorPassAttachment> baseAttachments,
        ReadOnlySpan<ColorPassAttachment> drawAttachments,
        ReadOnlySpan<ColorPassAttachment> drawBindings,
        nint root,
        nint pipeline,
        bool bindTypedNull)
    {
        var commands = (ID3D12GraphicsCommandList*)list;
        var baseColor = stackalloc float[] { 1, 1, 0, 1 };
        var drawColor = stackalloc float[] { 0, 0, 1, 1 };

        ClearSparseColorProbeMip(
            list: list,
            state: state,
            attachments: baseAttachments,
            color: baseColor);

        ClearSparseColorProbeMip(
            list: list,
            state: state,
            attachments: drawAttachments,
            color: drawColor);

        var viewport = new D3D12_VIEWPORT
            { Width = SparseColorProbeDrawExtent, Height = SparseColorProbeDrawExtent, MaxDepth = 1 };

        var scissor = new RECT { right = SparseColorProbeDrawExtent, bottom = SparseColorProbeDrawExtent };

        commands->SetGraphicsRootSignature(pRootSignature: (ID3D12RootSignature*)root);
        commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)pipeline);
        commands->IASetPrimitiveTopology(PrimitiveTopology: D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);

        commands->RSSetViewports(
            NumViewports: 1,
            pViewports: &viewport);

        commands->RSSetScissorRects(
            NumRects: 1,
            pRects: &scissor);

        BindColorPassAttachments(
            list: list,
            attachments: drawBindings,
            depth: null);

        commands->DrawInstanced(
            VertexCountPerInstance: 3,
            InstanceCount: 1,
            StartVertexLocation: 0,
            StartInstanceLocation: 0);

        // Include the hole in the publish request to verify that null attachments cannot become writers.
        var requestedWrites = bindTypedNull
            ? (1U << SparseColorProbeTargetCount) - 1
            : SparseColorProbeWritableSlots;

        FinishColorPassAttachments(
            list: list,
            state: state,
            attachments: drawBindings,
            writableSlots: requestedWrites);
    }

    private static void ClearSparseColorProbeMip(
        nint list,
        RecordedCommandState state,
        ReadOnlySpan<ColorPassAttachment> attachments,
        float* color)
    {
        BindColorPassAttachments(
            list: list,
            attachments: attachments,
            depth: null);

        foreach (var attachment in attachments)
        {
            ((ID3D12GraphicsCommandList*)list)->ClearRenderTargetView(
                RenderTargetView: new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = attachment.Descriptor },
                ColorRGBA: color,
                NumRects: 0,
                pRects: null);
        }

        // Sentinel setup initializes host storage. Only the test draw publishes guest writers.
        FinishColorPassAttachments(
            list: list,
            state: state,
            attachments: attachments,
            writableSlots: 0);
    }

    private static ulong GetSparseColorProbeFootprints(
        ReadOnlySpan<ColorPassAttachment> attachments,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT* footprints)
    {
        const ulong alignment = D3D12.D3D12_TEXTURE_DATA_PLACEMENT_ALIGNMENT;
        const int channels = 4;
        var end = 0UL;

        for (var slot = 0; slot < attachments.Length; slot++)
        {
            var description = ((ID3D12Resource*)attachments[index: slot].Host)->GetDesc();

            for (var mip = 0; mip < SparseColorProbeMipCount; mip++)
            {
                var footprint = footprints + slot * SparseColorProbeMipCount + mip;
                var extent = SparseColorProbeBaseExtent >> mip;
                ulong rowBytes = 0;

                _host->GetCopyableFootprints(
                    pResourceDesc: &description,
                    FirstSubresource: (uint)mip,
                    NumSubresources: 1,
                    BaseOffset: end,
                    pLayouts: footprint,
                    pNumRows: null,
                    pRowSizeInBytes: &rowBytes,
                    pTotalBytes: null);

                if (footprint->Offset != end
                    || footprint->Footprint.Width != extent
                    || footprint->Footprint.Height != extent
                    || rowBytes != (ulong)(extent * channels)
                    || footprint->Footprint.RowPitch < rowBytes)
                {
                    throw new InvalidOperationException(
                        message: $"Sparse color probe footprint differs for slot {slot}, mip {mip}.");
                }

                var rangeEnd = end + (ulong)footprint->Footprint.RowPitch * (uint)extent;

                end = (rangeEnd + alignment - 1) & ~(alignment - 1);
            }
        }

        return end;
    }

    private static void VerifySparseColorProbeWriters(
        ReadOnlySpan<nint> textures,
        nint queue)
    {
        for (var slot = 0; slot < textures.Length; slot++)
        {
            var expectedMipWriter = (SparseColorProbeWritableSlots & (1U << slot)) != 0
                ? queue
                : 0;

            var texture = textures[index: slot];

            if (GetResourceWriterQueue(resource: texture) != 0
                || GetColorSubresourceWriter(
                    value: texture,
                    subresource: SparseColorProbeBaseMip)
                != 0
                || GetColorSubresourceWriter(
                    value: texture,
                    subresource: SparseColorProbeDrawMip)
                != expectedMipWriter)
            {
                throw new InvalidOperationException(
                    message: $"Sparse color probe published the wrong writer for RTV {slot}.");
            }
        }
    }

    private static void VerifySampledTextureReadinessProbe(
        ReadOnlySpan<nint> textures,
        nint queue)
    {
        var resource = (ResourceObject*)textures[index: SparseColorProbeRedSlot];
        var view = new byte[40];

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: view,
            value: (uint)SparseColorProbeFormat);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: view.AsSpan(start: 4),
            value: 4);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: view.AsSpan(start: 8),
            value: 5768);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: view.AsSpan(start: 16),
            value: 1);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: view.AsSpan(start: 20),
            value: 1);

        var source = new TextureSource(
            Handle: 0,
            Token: 0,
            Kind: 18,
            Resource: (nint)resource,
            Generation: resource->Generation,
            Description: view);

        var binding = new PlanarColorTextureBinding(
            Source: source,
            Host: resource->HostResource);

        if (GetSampledTextureReadiness(
                binding: binding,
                queue: queue)
            != SampledTextureReadiness.Ready
            || GetSampledTextureReadiness(
                binding: binding,
                queue: queue ^ 1)
            != SampledTextureReadiness.ForeignQueue)
        {
            throw new InvalidOperationException(
                message: "Selected mip writer is not visible to the correct sampling queue.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: view.AsSpan(start: 16),
            value: 0);

        if (GetSampledTextureReadiness(
                binding: binding,
                queue: queue)
            != SampledTextureReadiness.Missing)
        {
            throw new InvalidOperationException(message: "Unpublished mip was accepted as initialized.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: view.AsSpan(start: 20),
            value: 2);

        if (GetSampledTextureReadiness(
                binding: binding,
                queue: queue)
            != SampledTextureReadiness.Partial
            || GetSampledTextureReadiness(
                binding: binding with { Source = source with { Generation = source.Generation + 1 } },
                queue: queue)
            != SampledTextureReadiness.Invalid)
        {
            throw new InvalidOperationException(message: "Partial or stale texture view readiness contract failed.");
        }

        Console.WriteLine(
            value: "[graphics-probe] Selected-mip sampling readiness passed against GPU MRT writer publication.");
    }

    private static void VerifySparseColorProbePixels(
        nint readback,
        ulong bytes,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT* footprints)
    {
        const int channels = 4;
        var resource = (ID3D12Resource*)readback;
        var read = new D3D12_RANGE { End = checked((nuint)bytes) };
        void* mapped = null;

        CheckHostResult(
            resultCode: resource->Map(
                Subresource: 0,
                pReadRange: &read,
                ppData: &mapped),
            operation: "sparse color probe readback map");

        try
        {
            if (mapped == null)
            {
                throw new InvalidOperationException(message: "Sparse color probe readback mapping is null.");
            }

            for (var slot = 0; slot < SparseColorProbeTargetCount; slot++)
            {
                for (var mip = 0; mip < SparseColorProbeMipCount; mip++)
                {
                    ReadOnlySpan<byte> expected = (slot, mip) switch
                    {
                        (var _, SparseColorProbeBaseMip) => [255, 255, 0, 255],
                        (SparseColorProbeRedSlot, var _) => [255, 0, 0, 255],
                        (SparseColorProbeGreenSlot, var _) => [0, 255, 0, 255],
                        var _ => [0, 0, 255, 255]
                    };

                    var footprint = footprints[slot * SparseColorProbeMipCount + mip];
                    var extent = SparseColorProbeBaseExtent >> mip;

                    for (var row = 0; row < extent; row++)
                    {
                        var pixels = EntityMaskProbeReadbackRow(
                            data: (byte*)mapped,
                            layout: footprint,
                            row: row);

                        for (var column = 0; column < extent; column++)
                        {
                            if (!new ReadOnlySpan<byte>(
                                    pointer: pixels + column * channels,
                                    length: channels).SequenceEqual(other: expected))
                            {
                                throw new InvalidOperationException(
                                    message:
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

            resource->Unmap(
                Subresource: 0,
                pWrittenRange: &written);
        }
    }

    private static void CreateSparseColorProbePipeline(
        out nint root,
        out nint pipeline)
    {
        var vertex = CompileHostShader(
                source: SparseColorProbeVertexShader,
                profile: "vs_5_1",
                report: Console.Error)
            ?? throw new InvalidOperationException(message: "Sparse color probe vertex shader compilation failed.");

        var pixel = CompileHostShader(
                source: SparseColorProbePixelShader,
                profile: "ps_5_1",
                report: Console.Error)
            ?? throw new InvalidOperationException(message: "Sparse color probe pixel shader compilation failed.");

        var signature = new D3D12_VERSIONED_ROOT_SIGNATURE_DESC
            { Version = D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1_1 };

        nint blob = 0;
        nint errors = 0;
        void* nativeRoot = null;
        void* nativePipeline = null;

        try
        {
            CheckHostResult(
                resultCode: SerializeWorkbenchRoot(
                    description: &signature,
                    blob: &blob,
                    errors: &errors),
                operation: "sparse color probe root serialization");

            RequireHostObject(
                value: blob,
                name: "sparse color probe serialized root");

            var bytes = ReadShaderBlob(
                blob: blob,
                limit: MaximumRootSignatureBytes);

            var rootId = RootSignatureId;

            fixed (byte* pointer = bytes)
            {
                CheckHostResult(
                    resultCode: CreateWorkbenchRootSignature(
                        nodes: 0,
                        data: pointer,
                        size: (nuint)bytes.Length,
                        iid: &rootId,
                        root: &nativeRoot),
                    operation: "sparse color probe root");
            }

            RequireHostObject(
                value: (nint)nativeRoot,
                name: "sparse color probe root");

            fixed (byte* vertexBytes = vertex)
            {
                fixed (byte* pixelBytes = pixel)
                {
                    var state = CreateEntityMaskHostState(root: (ID3D12RootSignature*)nativeRoot);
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

                    CheckHostResult(
                        resultCode: CreateWorkbenchGraphicsPipeline(
                            description: &state,
                            iid: &pipelineId,
                            pipeline: &nativePipeline),
                        operation: "sparse color probe pipeline");
                }
            }

            RequireHostObject(
                value: (nint)nativePipeline,
                name: "sparse color probe pipeline");

            root = (nint)nativeRoot;
            pipeline = (nint)nativePipeline;
            nativeRoot = nativePipeline = null;
        }
        finally
        {
            ReleaseHostObject(value: (nint)nativePipeline);
            ReleaseHostObject(value: (nint)nativeRoot);
            ReleaseHostObject(value: errors);
            ReleaseHostObject(value: blob);
        }
    }
}
