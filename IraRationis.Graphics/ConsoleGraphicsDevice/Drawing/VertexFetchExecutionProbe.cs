// /*
//  * @file VertexFetchExecutionProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\VertexFetchExecutionProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Device.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Synchronization;
using IraRationis.Shaders.VertexFetch;
using IraRationis.Shaders.VertexFetch.Models;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const uint VertexFetchProbeWidth = 16;

    private const uint VertexFetchProbeHeight = 16;

    private const uint VertexFetchProbePitch = 256;

    private const int VertexFetchProbeSourceBytes = 144;

    private const float VertexFetchProbeAlpha = 0.625f;

    // Opt-in proof of the translated pipeline on an independent host queue.
    // Never binds guest allocations, alters guest targets, or replaces the guest draw.
    private static readonly bool VerifyTranslatedDraw =
        Environment.GetEnvironmentVariable(variable: "IRX_VERIFY_TRANSLATED_DRAW") == "1";

    internal static void VerifyDepthlessVertexFetchGpu()
    {
        var pair = Rdna2VertexFetchCompiler.VerifySyntheticRecognition();
        var report = Console.Out;

        var vertex = CompileHostShader(
            source: pair.VertexSource,
            profile: "vs_5_1",
            report: report);

        var pixel = CompileHostShader(
            source: pair.PixelSource,
            profile: "ps_5_1",
            report: report);

        var rootBlob = SerializeHostRoot(
            pair: pair,
            report: report);

        if (vertex == null || pixel == null || rootBlob == null)
        {
            throw new InvalidOperationException(
                message: "Authored A8 vertex-fetch shaders or root could not be created.");
        }

        var guest = CreateAlphaVertexFetchProbeState();

        if (!TryPrepareVertexFetchHostState(
                guest: guest,
                depthBound: false,
                host: out var hostState,
                colorFormat: out var colorFormat)
            || colorFormat != HostTextureViewFormats.A8Unorm
            || ReferenceEquals(
                objA: guest,
                objB: hostState))
        {
            throw new InvalidOperationException(message: "Authored A8 target and no-DSV state failed normalization.");
        }

        void* root = null;
        nint pipeline = 0;

        try
        {
            var iid = RootSignatureId;

            fixed (byte* bytes = rootBlob)
            {
                CheckHostResult(
                    resultCode: CreateWorkbenchRootSignature(
                        nodes: 0,
                        data: bytes,
                        size: (nuint)rootBlob.Length,
                        iid: &iid,
                        root: &root),
                    operation: "authored A8 vertex-fetch root");
            }

            RequireHostObject(
                value: (nint)root,
                name: "authored A8 vertex-fetch root");

            pipeline = CreatePipelineCandidate(
                root: root,
                vertexShader: vertex,
                pixelShader: pixel,
                pipeline: hostState,
                report: report,
                allowDepthless: true,
                colorFormat: colorFormat);

            RequireHostObject(
                value: pipeline,
                name: "authored A8 vertex-fetch pipeline");

            ExecuteTranslatedDraw(
                pair: pair,
                root: (nint)root,
                pipeline: pipeline,
                colorFormat: colorFormat,
                depthBound: false,
                report: report);
        }
        finally
        {
            if (pipeline != 0)
            {
                _ = HostRelease(value: pipeline);
            }

            if (root != null)
            {
                _ = HostRelease(value: (nint)root);
            }
        }
    }

    private static GraphicsPipelineMetadata CreateAlphaVertexFetchProbeState()
    {
        var blend = new D3D12_BLEND_DESC();

        blend.RenderTarget[0] = new D3D12_RENDER_TARGET_BLEND_DESC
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

        var rasterizer = new D3D12_RASTERIZER_DESC
        {
            FillMode = D3D12_FILL_MODE.D3D12_FILL_MODE_SOLID,
            CullMode = D3D12_CULL_MODE.D3D12_CULL_MODE_NONE,
            DepthClipEnable = true
        };

        var targets = new D3D12_RT_FORMAT_ARRAY
        {
            NumRenderTargets = 1
        };

        targets.RTFormats[0] = DXGI_FORMAT.DXGI_FORMAT_A8_UNORM;

        var depth = new D3D12_DEPTH_STENCIL_DESC1
        {
            DepthEnable = true,
            DepthWriteMask = D3D12_DEPTH_WRITE_MASK.D3D12_DEPTH_WRITE_MASK_ALL,
            DepthFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_LESS
        };

        return new GraphicsPipelineMetadata(
            Root: 0,
            Shaders: [],
            State:
            [
                CreateVertexFetchProbeRecord(
                    kind: 8,
                    payload: blend),
                CreateVertexFetchProbeRecord(
                    kind: 9,
                    payload: uint.MaxValue),
                CreateVertexFetchProbeRecord(
                    kind: 10,
                    payload: rasterizer),
                CreateVertexFetchProbeRecord(
                    kind: 14,
                    payload: D3D12_PRIMITIVE_TOPOLOGY_TYPE.D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE),
                CreateVertexFetchProbeRecord(
                    kind: 15,
                    payload: targets),
                CreateVertexFetchProbeRecord(
                    kind: 16,
                    payload: DXGI_FORMAT.DXGI_FORMAT_UNKNOWN),
                CreateVertexFetchProbeRecord(
                    kind: 17,
                    payload: new DXGI_SAMPLE_DESC { Count = 1 }),
                CreateVertexFetchProbeRecord(
                    kind: 21,
                    payload: depth)
            ],
            IsStream: true,
            CompleteStream: true);
    }

    private static PipelineStateRecord CreateVertexFetchProbeRecord<T>(
        uint kind,
        T payload) where T : unmanaged
    {
        var bytes = new byte[(sizeof(uint) + sizeof(T) + 7) & ~7];

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes,
            value: kind);

        MemoryMarshal.Write(
            destination: bytes.AsSpan(start: sizeof(uint)),
            value: in payload);

        return
            new PipelineStateRecord(
                Kind: kind,
                Bytes: bytes);
    }

    private static void VerifyVertexFetchTranslatedDraw(
        VertexFetchShaderPair pair,
        nint root,
        nint pipeline,
        uint colorFormat,
        bool depthBound,
        TextWriter report)
    {
        if (!VerifyTranslatedDraw)
        {
            return;
        }

        if (pair.Position
            != new VertexFetchField(
                HeaderOffset: 0,
                Components: 3)
            || pair.Attribute
            != new VertexFetchField(
                HeaderOffset: 12,
                Components: 4))
        {
            report.WriteLine(
                value: "[graphics] IRX-GFX-DRAW-R11: synthetic fixture does not match the translated fetch layout.");

            return;
        }

        report.WriteLine(
            value: "[graphics] IRX-GFX-DRAW-R11: starting isolated translated GPU draw (synthetic inputs).");

        report.Flush();

        Console.Error.WriteLine(value: "[graphics] IRX-GFX-DRAW-R11: starting isolated translated GPU draw.");

        try
        {
            ExecuteTranslatedDraw(
                pair: pair,
                root: root,
                pipeline: pipeline,
                colorFormat: colorFormat,
                depthBound: depthBound,
                report: report);
        }
        catch (Exception exception) when (exception
                                              is InvalidOperationException
                                              or ArgumentException
                                              or OverflowException
                                              or OutOfMemoryException)
        {
            report.WriteLine(
                value: $"[graphics] IRX-GFX-DRAW-R11: FAILED: {exception.GetType().Name}: {exception.Message}");
        }
    }

    private static void ExecuteTranslatedDraw(
        VertexFetchShaderPair pair,
        nint root,
        nint pipeline,
        uint colorFormat,
        bool depthBound,
        TextWriter report)
    {
        nint queue = 0;
        nint allocator = 0;
        nint list = 0;
        nint upload = 0;
        nint color = 0;
        nint depth = 0;
        nint readback = 0;
        nint rtvHeap = 0;
        nint dsvHeap = 0;

        var device = (nint)_host;

        try
        {
            var queueDescription = default(GraphicsQueueDescription);
            var queueId = QueueId;

            CheckHostResult(
                resultCode: ((delegate* unmanaged[Stdcall]<nint, GraphicsQueueDescription*, Guid*, nint*, int>)Slot(
                    value: device,
                    index: 8))(
                    device,
                    &queueDescription,
                    &queueId,
                    &queue),
                operation: "R11 direct queue");

            var allocatorId = AllocatorId;

            CheckHostResult(
                resultCode: ((delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)Slot(
                    value: device,
                    index: 9))(
                    device,
                    0,
                    &allocatorId,
                    &allocator),
                operation: "R11 allocator");

            var listId = HostListId;

            CheckHostResult(
                resultCode: ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint, nint, Guid*, nint*, int>)Slot(
                    value: device,
                    index: 12))(
                    device,
                    0,
                    0,
                    allocator,
                    pipeline,
                    &listId,
                    &list),
                operation: "R11 command list");

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: VertexFetchProbeSourceBytes),
                    heapKind: 2,
                    state: GenericRead,
                    output: &upload),
                operation: "R11 vertex-pulling upload");

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: VertexFetchProbePitch * VertexFetchProbeHeight),
                    heapKind: 3,
                    state: CopyDestination,
                    output: &readback),
                operation: "R11 readback");

            var texture = new ResourceDescription
            {
                Dimension = 3,
                Width = VertexFetchProbeWidth,
                Height = VertexFetchProbeHeight,
                DepthOrArraySize = 1,
                MipLevels = 1,
                Format = colorFormat,
                SampleCount = 1,
                Flags = 1
            };

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: texture,
                    heapKind: 1,
                    state: 0,
                    output: &color),
                operation: "R11 color target");

            if (depthBound)
            {
                texture.Format = 20;
                texture.Flags = 2;

                CheckHostResult(
                    resultCode: CreateHostResource(
                        description: texture,
                        heapKind: 1,
                        state: 0,
                        output: &depth),
                    operation: "R11 depth target");
            }

            if (queue == 0
                || allocator == 0
                || list == 0
                || upload == 0
                || readback == 0
                || color == 0
                || (depthBound && depth == 0))
            {
                throw new InvalidOperationException(message: "R11 host creation returned a null object.");
            }

            var alphaOnly = colorFormat == HostTextureViewFormats.A8Unorm;

            WriteSyntheticVertexFetchSource(
                pair: pair,
                upload: upload,
                alphaOnly: alphaOnly);

            rtvHeap = CreateShaderViewHeap(
                device: device,
                kind: 2);

            var rtv = ((ID3D12DescriptorHeap*)rtvHeap)->GetCPUDescriptorHandleForHeapStart();

            if (rtv.ptr == 0)
            {
                throw new InvalidOperationException(message: "R11 host view heap returned an invalid handle.");
            }

            var host = (ID3D12Device*)device;

            host->CreateRenderTargetView(
                pResource: (ID3D12Resource*)color,
                pDesc: null,
                DestDescriptor: rtv);

            var dsv = default(D3D12_CPU_DESCRIPTOR_HANDLE);

            if (depthBound)
            {
                dsvHeap = CreateShaderViewHeap(
                    device: device,
                    kind: 3);

                dsv = ((ID3D12DescriptorHeap*)dsvHeap)->GetCPUDescriptorHandleForHeapStart();

                if (dsv.ptr == 0)
                {
                    throw new InvalidOperationException(
                        message: "R11 host depth view heap returned an invalid handle.");
                }

                host->CreateDepthStencilView(
                    pResource: (ID3D12Resource*)depth,
                    pDesc: null,
                    DestDescriptor: dsv);
            }

            var commands = (ID3D12GraphicsCommandList*)list;
            var gpuAddress = ((ID3D12Resource*)upload)->GetGPUVirtualAddress();

            if (gpuAddress == 0 || (gpuAddress & 3UL) != 0)
            {
                throw new InvalidOperationException(message: "R11 upload GPU virtual address is invalid.");
            }

            TransitionHostResource(
                list: list,
                resource: color,
                before: 0,
                after: 4);

            var clear = stackalloc float[4]
            {
                0, 0, 0, alphaOnly
                    ? 0.0f
                    : 1.0f
            };

            commands->ClearRenderTargetView(
                RenderTargetView: rtv,
                ColorRGBA: clear,
                NumRects: 0,
                pRects: null);

            if (depthBound)
            {
                TransitionHostResource(
                    list: list,
                    resource: depth,
                    before: 0,
                    after: 0x10);

                commands->ClearDepthStencilView(
                    DepthStencilView: dsv,
                    ClearFlags: (D3D12_CLEAR_FLAGS)3,
                    Depth: 1.0f,
                    Stencil: 0,
                    NumRects: 0,
                    pRects: null);
            }

            commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)pipeline);

            commands->SetGraphicsRootSignature(pRootSignature: (ID3D12RootSignature*)root);

            commands->SetGraphicsRootShaderResourceView(
                RootParameterIndex: 0,
                BufferLocation: gpuAddress);

            commands->IASetPrimitiveTopology(PrimitiveTopology: (D3D_PRIMITIVE_TOPOLOGY)4);

            var viewport = new D3D12_VIEWPORT
                { Width = VertexFetchProbeWidth, Height = VertexFetchProbeHeight, MaxDepth = 1.0f };

            var scissor = new RECT { right = (int)VertexFetchProbeWidth, bottom = (int)VertexFetchProbeHeight };

            commands->RSSetViewports(
                NumViewports: 1,
                pViewports: &viewport);

            commands->RSSetScissorRects(
                NumRects: 1,
                pRects: &scissor);

            commands->OMSetRenderTargets(
                NumRenderTargetDescriptors: 1,
                pRenderTargetDescriptors: &rtv,
                RTsSingleHandleToDescriptorRange: false,
                pDepthStencilDescriptor: depthBound
                    ? &dsv
                    : null);

            commands->DrawInstanced(
                VertexCountPerInstance: 3,
                InstanceCount: 1,
                StartVertexLocation: 0,
                StartInstanceLocation: 0);

            TransitionHostResource(
                list: list,
                resource: color,
                before: 4,
                after: CopySource);

            if (depthBound)
            {
                TransitionHostResource(
                    list: list,
                    resource: depth,
                    before: 0x10,
                    after: 0);
            }

            var from = new ClearProbeCopyLocation { Resource = color };

            var destination = new ClearProbeCopyLocation
            {
                Resource = readback,
                Kind = 1,
                Format = colorFormat,
                Width = VertexFetchProbeWidth,
                Height = VertexFetchProbeHeight,
                Depth = 1,
                Pitch = VertexFetchProbePitch
            };

            ((delegate* unmanaged[Stdcall]<nint, ClearProbeCopyLocation*, uint, uint, uint, ClearProbeCopyLocation*,
                void*, void>)Slot(
                value: list,
                index: 16))(
                list,
                &destination,
                0,
                0,
                0,
                &from,
                null);

            TransitionHostResource(
                list: list,
                resource: color,
                before: CopySource,
                after: 0);

            CheckHostResult(
                resultCode: commands->Close(),
                operation: "R11 command list close");

            // Construct the completion fence before submission. Existing wait logic is fail-fast on
            // uncertain completion, so in-flight objects are never released on a recoverable error.
            using var completion = new HostCompletionFence();

            ((delegate* unmanaged[Stdcall]<nint, uint, nint*, void>)Slot(
                value: queue,
                index: 10))(
                queue,
                1,
                &list);

            completion.Wait(queue: queue);

            VerifyVertexFetchProbeReadback(
                readback: readback,
                alphaOnly: alphaOnly,
                report: report);
        }
        finally
        {
            // Root and PSO are borrowed from the caller and remain live through completion.
            foreach (var handle in new[]
                         {
                             list,
                             rtvHeap,
                             dsvHeap,
                             readback,
                             depth,
                             color,
                             upload,
                             allocator,
                             queue
                         }
                         .Where(predicate: static handle => handle != 0))
            {
                _ = HostRelease(value: handle);
            }
        }
    }

    internal static nint CreateShaderViewHeap(
        nint device,
        uint kind)
    {
        var description = new DescriptorHeapDescription { Kind = kind, Count = 1 };
        var iid = DescriptorHeapId;

        nint heap = 0;

        var resultCode =
            ((delegate* unmanaged[Stdcall]<nint, DescriptorHeapDescription*, Guid*, nint*, int>)Slot(
                value: device,
                index: 14))(
                device,
                &description,
                &iid,
                &heap);

        if (resultCode >= 0 && heap != 0)
        {
            return heap;
        }

        if (heap != 0)
        {
            _ = HostRelease(value: heap);
        }

        throw new InvalidOperationException(message: $"R11 descriptor heap creation failed: 0x{resultCode:X8}.");
    }

    private static void WriteSyntheticVertexFetchSource(
        VertexFetchShaderPair pair,
        nint upload,
        bool alphaOnly)
    {
        Span<byte> source = stackalloc byte[VertexFetchProbeSourceBytes];

        source.Clear();

        const uint positionBase = 48;
        const uint attributeBase = 96;

        if (pair.Position.HeaderOffset > positionBase - sizeof(uint)
            || pair.Attribute.HeaderOffset > positionBase - sizeof(uint))
        {
            throw new InvalidOperationException(message: "R11 authored source header would overlap vertex data.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: source[(int)pair.Position.HeaderOffset..],
            value: (positionBase << 7) | (12U << 3) | 3U);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: source[(int)pair.Attribute.HeaderOffset..],
            value: (attributeBase << 7) | (16U << 3) | 4U);

        ReadOnlySpan<float> positions = [-0.75f, -0.75f, 0.5f, 0.0f, 0.75f, 0.5f, 0.75f, -0.75f, 0.5f];

        for (var index = 0; index < positions.Length; index++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(
                destination: source[((int)positionBase + index * sizeof(float))..],
                value: positions[index: index]);
        }

        // Distinct attributes make an accidental interpolated or wrong provoking-vertex output observable.
        var attributes = alphaOnly
            ? new[] { 0.25f, 0.5f, 0.75f, VertexFetchProbeAlpha, 1.0f, 0.0f, 0.0f, 0.125f, 0.0f, 1.0f, 0.0f, 0.875f }
            : new[] { 0.25f, 0.5f, 0.75f, 1.0f, 1.0f, 0.0f, 0.0f, 1.0f, 0.0f, 1.0f, 0.0f, 1.0f };

        for (var index = 0; index < attributes.Length; index++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(
                destination: source[((int)attributeBase + index * sizeof(float))..],
                value: attributes[index]);
        }

        if (!Rdna2VertexFetchCompiler.TryGetReadExtent(
                pair: pair,
                header: source,
                firstVertex: 0,
                vertexCount: 3,
                maximumBytes: VertexFetchProbeSourceBytes,
                bytes: out var extent)
            || extent != VertexFetchProbeSourceBytes)
        {
            throw new InvalidOperationException(message: "R11 synthetic vertex source extent is inconsistent.");
        }

        var noRead = default(HostRange);

        void* mapped = null;

        CheckHostResult(
            resultCode: ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(
                value: upload,
                index: 8))(
                upload,
                0,
                &noRead,
                &mapped),
            operation: "R11 upload map");

        try
        {
            if (mapped == null)
            {
                throw new InvalidOperationException(message: "R11 upload map returned null.");
            }

            source.CopyTo(
                destination: new Span<byte>(
                    pointer: mapped,
                    length: VertexFetchProbeSourceBytes));
        }
        finally
        {
            var written = new HostRange
            {
                End = mapped == null
                    ? 0U
                    : VertexFetchProbeSourceBytes
            };

            ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)Slot(
                value: upload,
                index: 9))(
                upload,
                0,
                &written);
        }
    }

    private static void VerifyVertexFetchProbeReadback(
        nint readback,
        bool alphaOnly,
        TextWriter report)
    {
        var range = new HostRange { End = VertexFetchProbePitch * VertexFetchProbeHeight };

        void* mapped = null;

        CheckHostResult(
            resultCode: ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(
                value: readback,
                index: 8))(
                readback,
                0,
                &range,
                &mapped),
            operation: "R11 readback map");

        try
        {
            if (mapped == null)
            {
                throw new InvalidOperationException(message: "R11 readback map returned null.");
            }

            var pixels = (byte*)mapped;

            if (alphaOnly)
            {
                VerifyAlphaVertexFetchReadback(
                    pixels: pixels,
                    report: report);

                return;
            }

            var center = pixels + VertexFetchProbeHeight / 2 * VertexFetchProbePitch + VertexFetchProbeWidth / 2 * 4;
            var colored = 0;
            var unexpected = 0;

            for (var coordinateY = 0U; coordinateY < VertexFetchProbeHeight; coordinateY++)
            {
                for (var coordinateX = 0U; coordinateX < VertexFetchProbeWidth; coordinateX++)
                {
                    var pixel = pixels + coordinateY * VertexFetchProbePitch + coordinateX * 4;

                    if (VertexFetchProbeExpectedColor(pixel: pixel))
                    {
                        colored++;
                    }
                    else if (pixel[0] != 0 || pixel[1] != 0 || pixel[2] != 0 || pixel[3] != 255)
                    {
                        unexpected++;
                    }
                }
            }

            report.WriteLine(
                value: $"[graphics] R11 readback center=({center[0]},{center[1]},{center[2]},{center[3]}) "
                + $"corner=({pixels[0]},{pixels[1]},{pixels[2]},{pixels[3]}) matchingPixels={colored} unexpectedPixels={unexpected}.");

            if (!VertexFetchProbeExpectedColor(pixel: center)
                || pixels[0] != 0
                || pixels[1] != 0
                || pixels[2] != 0
                || pixels[3] != 255
                || colored is < 32 or > 128
                || unexpected != 0)
            {
                throw new InvalidOperationException(
                    message: "R11 translated triangle did not match expected readback.");
            }

            report.WriteLine(
                value: "[graphics] IRX-GFX-DRAW-R11: PASS: translated shaders, root SRV, native PSO, "
                + "DrawInstanced, fence completion and GPU pixel readback (synthetic inputs only).");
        }
        finally
        {
            var written = default(HostRange);

            ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)Slot(
                value: readback,
                index: 9))(
                readback,
                0,
                &written);
        }
    }

    private static bool VertexFetchProbeExpectedColor(
        byte* pixel)
    {
        return Math.Abs(value: pixel[0] - 64) <= 1
            && Math.Abs(value: pixel[1] - 128) <= 1
            && Math.Abs(value: pixel[2] - 191) <= 1
            && pixel[3] == 255;
    }

    private static void VerifyAlphaVertexFetchReadback(
        byte* pixels,
        TextWriter report)
    {
        var expected = (int)Math.Round(a: VertexFetchProbeAlpha * byte.MaxValue);
        var center = pixels[VertexFetchProbeHeight / 2 * VertexFetchProbePitch + VertexFetchProbeWidth / 2];
        var covered = 0;
        var unexpected = 0;

        for (var row = 0U; row < VertexFetchProbeHeight; row++)
        {
            for (var column = 0U; column < VertexFetchProbeWidth; column++)
            {
                var alpha = pixels[row * VertexFetchProbePitch + column];

                if (Math.Abs(value: alpha - expected) <= 1)
                {
                    covered++;
                }
                else if (alpha != 0)
                {
                    unexpected++;
                }
            }
        }

        if (Math.Abs(value: center - expected) > 1 || pixels[0] != 0 || covered is < 32 or > 128 || unexpected != 0)
        {
            throw new InvalidOperationException(
                message:
                $"Depthless A8 vertex-fetch readback differed: center={center}, covered={covered}, unexpected={unexpected}.");
        }

        report.WriteLine(
            value:
            $"[graphics-probe] Depthless A8 vertex-fetch passed GPU alpha readback (alpha={center}, tolerance=1).");
    }
}
