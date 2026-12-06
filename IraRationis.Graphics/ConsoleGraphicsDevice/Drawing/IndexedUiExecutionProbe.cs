// /*
//  * @file IndexedUiExecutionProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\IndexedUiExecutionProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Runtime.InteropServices;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Raster;
using IraRationis.Shaders.Raster.Models;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const uint IndexedUiProbeComponentMapping = 5768;

    private const float IndexedUiProbeCoverageThreshold = 0.5f;

    private const float IndexedUiProbeCoverageAboveThreshold = 0.75f;

    private const float IndexedUiProbeCoverageBelowThreshold = 0.25f;

    private const float IndexedUiProbeCoveredOpacity = 0.25f;

    internal static void VerifyIndexedUiGpu(
        nint queue)
    {
        VerifyIndexedUiGpu(
            queue: queue,
            variant: IndexedUiVariant.BatchedMask);

        VerifyIndexedUiGpu(
            queue: queue,
            variant: IndexedUiVariant.Dithered);

        VerifyIndexedUiGpu(
            queue: queue,
            variant: IndexedUiVariant.DualAlphaMask);

        VerifyIndexedUiGpu(
            queue: queue,
            variant: IndexedUiVariant.BatchedDualTexture);
    }

    private static void VerifyIndexedUiGpu(
        nint queue,
        IndexedUiVariant variant)
    {
        var alphaOnly = variant == IndexedUiVariant.Dithered;

        var indexedUiProbeProgram = IndexedUiProbeProgram(variant: variant);

        var vertex = CompileHostShader(
            source: indexedUiProbeProgram.Vertex,
            profile: IndexedUiVertexShaderProfile,
            report: Console.Out);

        var pixel = CompileHostShader(
            source: indexedUiProbeProgram.Pixel,
            profile: IndexedUiPixelShaderProfile,
            report: Console.Out);

        var rootBytes = SerializeIndexedUiRoot(
            twoTextures: IndexedUiCompiler.TextureCount(variant: variant) == 2,
            usesSampler: IndexedUiUsesSampler(variant: variant));

        if (vertex == null || pixel == null || rootBytes == null)
        {
            throw new InvalidOperationException(
                message: $"{indexedUiProbeProgram.Name} shader or root compilation failed.");
        }

        var template = CreateAlphaVertexFetchProbeState();
        var formats = new D3D12_RT_FORMAT_ARRAY { NumRenderTargets = 1 };

        formats.RTFormats[0] =
            alphaOnly
                ? DXGI_FORMAT.DXGI_FORMAT_A8_UNORM
                : DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;

        var depthFormat =
            alphaOnly
                ? DXGI_FORMAT.DXGI_FORMAT_UNKNOWN
                : DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT_S8X24_UINT;

        var blend = template.State.Single(predicate: static record => record.Kind == 8);

        if (alphaOnly)
        {
            var alphaBlend = MemoryMarshal.Read<D3D12_BLEND_DESC>(source: blend.Bytes.AsSpan(start: 4));

            alphaBlend.RenderTarget[0].BlendEnable = true;
            alphaBlend.RenderTarget[0].SrcBlend = D3D12_BLEND.D3D12_BLEND_SRC_ALPHA;
            alphaBlend.RenderTarget[0].DestBlend = D3D12_BLEND.D3D12_BLEND_INV_SRC_ALPHA;
            alphaBlend.RenderTarget[0].DestBlendAlpha = D3D12_BLEND.D3D12_BLEND_INV_SRC_ALPHA;

            blend = CreateVertexFetchProbeRecord(
                kind: 8,
                payload: alphaBlend);
        }

        var state = new GraphicsPipelineMetadata(
            Root: 0,
            Shaders: [],
            State:
            [
                .. template.State.Where(predicate: static record => record.Kind is not (8 or 15 or 16 or 21)),
                blend,
                CreateVertexFetchProbeRecord(
                    kind: 15,
                    payload: formats),
                CreateVertexFetchProbeRecord(
                    kind: 16,
                    payload: depthFormat),
                CreateVertexFetchProbeRecord(
                    kind: 21,
                    payload: new D3D12_DEPTH_STENCIL_DESC1
                    {
                        DepthFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_ALWAYS,
                        FrontFace = RasterStencil(),
                        BackFace = RasterStencil()
                    })
            ],
            IsStream: true,
            CompleteStream: true,
            InputLayout: indexedUiProbeProgram.Elements);

        if (!TryPrepareIndexedUiHostState(
                metadata: state,
                variant: variant,
                normalized: out var hostState,
                colorFormat: out var colorFormat)
            || colorFormat != (uint)formats.RTFormats[0])
        {
            throw new InvalidOperationException(
                message: $"{indexedUiProbeProgram.Name} target formats or depth state rejected.");
        }

        if (alphaOnly
            && TryPrepareIndexedUiHostState(
                metadata: state,
                variant: IndexedUiVariant.BatchedMask,
                normalized: out var _,
                colorFormat: out var _))
        {
            throw new InvalidOperationException(
                message: "Indexed UI A8 support accepted an unverified shader variant.");
        }

        void* root = null;
        nint pipeline = 0;

        try
        {
            var iid = RootSignatureId;

            fixed (byte* bytes = rootBytes)
            {
                CheckHostResult(
                    resultCode: CreateWorkbenchRootSignature(
                        nodes: 0,
                        data: bytes,
                        size: (nuint)rootBytes.Length,
                        iid: &iid,
                        root: &root),
                    operation: $"{indexedUiProbeProgram.Name} root");
            }

            RequireHostObject(
                value: (nint)root,
                name: $"{indexedUiProbeProgram.Name} root");

            pipeline =
                CreatePlanarColorPipeline(
                    root: root,
                    vertexShader: vertex,
                    pixelShader: pixel,
                    metadata: hostState,
                    elements: indexedUiProbeProgram.Elements,
                    report: Console.Out,
                    colorFormat: colorFormat);

            RequireHostObject(
                value: pipeline,
                name: $"{indexedUiProbeProgram.Name} pipeline");

            RunIndexedUiGpuDraw(
                queue: Host(value: queue),
                root: (nint)root,
                pipeline: pipeline,
                variant: variant,
                colorFormat: colorFormat);

            if (variant == IndexedUiVariant.BatchedDualTexture)
            {
                RunIndexedUiGpuDraw(
                    queue: Host(value: queue),
                    root: (nint)root,
                    pipeline: pipeline,
                    variant: variant,
                    colorFormat: colorFormat,
                    depthCoverage: true);

                RunIndexedUiGpuDraw(
                    queue: Host(value: queue),
                    root: (nint)root,
                    pipeline: pipeline,
                    variant: variant,
                    colorFormat: colorFormat,
                    coveredOpacity: IndexedUiCoverageParameters.IdentityOpacity);
            }
        }
        finally
        {
            ReleaseHostObject(value: pipeline);
            ReleaseHostObject(value: (nint)root);
        }
    }

    private static (string Name, string Vertex, string Pixel, VertexInputElement[] Elements) IndexedUiProbeProgram(
        IndexedUiVariant variant)
    {
        return variant switch
        {
            IndexedUiVariant.Dithered => ("dithered indexed UI A8", IndexedUiCompiler.VertexSource,
                IndexedUiCompiler.PixelSource,
                [
                    new VertexInputElement(
                        Name: "COLOR",
                        Index: 0,
                        Format: 28,
                        Slot: 0,
                        Offset: 0,
                        Class: 0,
                        Step: 0),
                    new VertexInputElement(
                        Name: "POSITION",
                        Index: 0,
                        Format: 16,
                        Slot: 0,
                        Offset: 4,
                        Class: 0,
                        Step: 0)
                ]),
            IndexedUiVariant.DualAlphaMask => ("dual-alpha indexed UI", IndexedUiCompiler.DualAlphaVertexSource,
                IndexedUiCompiler.DualAlphaPixelSource, [
                    new VertexInputElement(
                        Name: "COLOR",
                        Index: 0,
                        Format: 28,
                        Slot: 0,
                        Offset: 0,
                        Class: 0,
                        Step: 0),
                    new VertexInputElement(
                        Name: "TEXCOORD",
                        Index: 0,
                        Format: 16,
                        Slot: 0,
                        Offset: 4,
                        Class: 0,
                        Step: 0),
                    new VertexInputElement(
                        Name: "POSITION",
                        Index: 0,
                        Format: 16,
                        Slot: 0,
                        Offset: 12,
                        Class: 0,
                        Step: 0)
                ]),
            IndexedUiVariant.BatchedMask or IndexedUiVariant.BatchedDualTexture => (
                variant == IndexedUiVariant.BatchedMask
                    ? "batched indexed UI"
                    : "batched dual-texture indexed UI",
                variant == IndexedUiVariant.BatchedMask
                    ? IndexedUiCompiler.BatchedMaskVertexSource
                    : IndexedUiCompiler.BatchedDualTextureVertexSource,
                variant == IndexedUiVariant.BatchedMask
                    ? IndexedUiCompiler.BatchedMaskPixelSource
                    : IndexedUiCompiler.BatchedDualTexturePixelSource, [
                    new VertexInputElement(
                        Name: "COLOR",
                        Index: 0,
                        Format: 28,
                        Slot: 0,
                        Offset: 0,
                        Class: 0,
                        Step: 0),
                    new VertexInputElement(
                        Name: "COLOR",
                        Index: 1,
                        Format: 28,
                        Slot: 0,
                        Offset: 4,
                        Class: 0,
                        Step: 0),
                    new VertexInputElement(
                        Name: "POSITION",
                        Index: 0,
                        Format: 16,
                        Slot: 0,
                        Offset: 8,
                        Class: 0,
                        Step: 0)
                ]),
            var _ => throw new ArgumentOutOfRangeException(paramName: nameof(variant))
        };
    }

    private static void RunIndexedUiGpuDraw(
        nint queue,
        nint root,
        nint pipeline,
        IndexedUiVariant variant,
        uint colorFormat,
        bool depthCoverage = false,
        float coveredOpacity = IndexedUiProbeCoveredOpacity)
    {
        const int width = 8;
        const int height = 4;
        const int rowPitch = 256;
        const int vertexOffset = 512;
        const int textureOffset = 1024;
        const int secondaryTextureOffset = 1536;
        const int pixelConstantOffset = IndexedUiConstantAlignment;
        const int dualTextureTexels = 4;

        var alphaOnly = colorFormat == HostTextureViewFormats.A8Unorm;
        var dualMask = variant == IndexedUiVariant.DualAlphaMask;
        var dualTexture = variant == IndexedUiVariant.BatchedDualTexture;
        var usesSampler = IndexedUiUsesSampler(variant: variant);

        var textureWidth = dualTexture
            ? dualTextureTexels
            : 2;

        var textureFormat = dualMask
            ? HostTextureViewFormats.A8Unorm
            : (uint)DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;

        var coverageTextureFormat = depthCoverage
            ? HostTextureViewFormats.DepthPlaneViewFormat
            : (uint)DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT;

        var secondaryTextureFormat = dualMask
            ? HostTextureViewFormats.A8Unorm
            : coverageTextureFormat;

        var secondaryView = CreateIndexedUiProbeTextureView(format: secondaryTextureFormat);
        var stride = (int)IndexedUiCompiler.VertexStride(variant: variant);
        var indexOffset = vertexOffset + 8 * stride;

        ReadOnlySpan<ushort> indices = [0, 1, 2, 2, 1, 3, 4, 5, 6, 6, 5, 7];

        var upload = new byte[alphaOnly
            ? secondaryTextureOffset + rowPitch * height
            : dualMask || dualTexture
                ? secondaryTextureOffset + rowPitch
                : textureOffset + rowPitch];

        var constants = MemoryMarshal.Cast<byte, float>(
            span: upload.AsSpan(
                start: 0,
                length: vertexOffset));

        if (alphaOnly)
        {
            constants
                .Slice(
                    start: 4,
                    length: 4)
                .Fill(value: 1);

            constants[index: 8] = 1;
            constants[index: 13] = 1;
            constants[index: 16] = 0.5f;
            constants[index: 19] = 0.5f;
            constants[index: 23] = 0.5f;

            MemoryMarshal
                .Cast<byte, float>(span: upload.AsSpan(start: secondaryTextureOffset))
                .Fill(value: 0.5f);
        }
        else if (dualMask)
        {
            constants
                .Slice(
                    start: 4,
                    length: 4)
                .Fill(value: 1);

            constants[index: 8] = 0.5f;
            constants[index: 11] = 0.5f;
            constants[index: 15] = 0.5f;
            constants[index: 16] = 1;
            constants[index: 21] = 1;
        }
        else if (dualTexture)
        {
            var batchFloats = IndexedUiCompiler.BatchConstantBytes(variant: variant) / sizeof(float);

            WriteIndexedUiDualTextureProbeBatch(
                batch: constants.Slice(
                    start: batchFloats,
                    length: batchFloats),
                clipX: -0.5f,
                multiplyColor: true);

            WriteIndexedUiDualTextureProbeBatch(
                batch: constants.Slice(
                    start: 2 * batchFloats,
                    length: batchFloats),
                clipX: 0.5f,
                multiplyColor: false);

            WriteIndexedUiDualTextureProbeInputs(
                upload: upload,
                pixelOffset: pixelConstantOffset,
                selectionOffset: textureOffset,
                width: width,
                height: height,
                textureWidth: dualTextureTexels,
                coveredOpacity: coveredOpacity);

            if (!depthCoverage)
            {
                ReadOnlySpan<float> coverage =
                [
                    IndexedUiProbeCoverageAboveThreshold, IndexedUiProbeCoverageThreshold,
                    IndexedUiProbeCoverageAboveThreshold, IndexedUiProbeCoverageBelowThreshold
                ];

                MemoryMarshal
                    .AsBytes(span: coverage)
                    .CopyTo(destination: upload.AsSpan(start: secondaryTextureOffset));
            }
        }
        else
        {
            WriteIndexedUiProbeBatch(
                batch: constants.Slice(
                    start: 24,
                    length: 24),
                clipX: -0.5f,
                multiplyColor: true);

            WriteIndexedUiProbeBatch(
                batch: constants.Slice(
                    start: 48,
                    length: 24),
                clipX: 0.5f,
                multiplyColor: false);
        }

        for (var vertex = 0; vertex < 8; vertex++)
        {
            var destination =
                upload.AsSpan(
                    start: vertexOffset + vertex * stride,
                    length: stride);

            destination[index: 0] = 64;
            destination[index: 1] = 128;
            destination[index: 2] = 192;

            destination[index: 3] = !alphaOnly || vertex < 4
                ? (byte)255
                : (byte)128;

            if (dualMask)
            {
                var textureCoordinate =
                    MemoryMarshal.Cast<byte, float>(
                        span: destination.Slice(
                            start: 4,
                            length: 8));

                textureCoordinate[index: 0] = vertex < 4
                    ? 0.75f
                    : 0.25f;

                textureCoordinate[index: 1] = 0.5f;
            }
            else if (!alphaOnly)
            {
                destination[index: 6] = vertex < 4
                    ? (byte)1
                    : (byte)2;

                destination[index: 7] = vertex < 4
                    ? (byte)255
                    : (byte)128;
            }

            var position = MemoryMarshal.Cast<byte, float>(
                span: destination[(dualMask
                    ? 12
                    : alphaOnly
                        ? 4
                        : 8)..]);

            var rightEdge = (vertex & 2) != 0;

            position[index: 0] = rightEdge
                ? 1
                : -1;

            if (alphaOnly || dualMask)
            {
                var halfCenter = vertex < 4
                    ? -0.5f
                    : 0.5f;

                position[index: 0] = position[index: 0] * 0.5f + halfCenter;
            }

            position[index: 1] = (vertex & 1) == 0
                ? -1
                : 1;
        }

        MemoryMarshal
            .AsBytes(span: indices)
            .CopyTo(destination: upload.AsSpan(start: indexOffset));

        if (dualMask)
        {
            upload[textureOffset] = 64;
            upload[textureOffset + 1] = 192;
            upload[secondaryTextureOffset] = 255;
            upload[secondaryTextureOffset + 1] = 128;
        }
        else if (!dualTexture)
        {
            upload[textureOffset + 3] = 64;
            upload[textureOffset + 7] = 192;
        }

        nint texture = 0, secondaryTexture = 0, output = 0, readback = 0, rtvHeap = 0, samplerHeap = 0, dsvHeap = 0;

        try
        {
            var textureDescription = RasterTexture(
                width: textureWidth,
                height: 1,
                flags: 0);

            textureDescription.Format = textureFormat;

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: textureDescription,
                    heapKind: 1,
                    state: 0,
                    output: &texture),
                operation: "indexed UI texture");

            var targetDescription = RasterTexture(
                width: width,
                height: height,
                flags: 1);

            targetDescription.Format = colorFormat;

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: targetDescription,
                    heapKind: 1,
                    state: 0,
                    output: &output),
                operation: "indexed UI target");

            if (alphaOnly || dualMask || dualTexture)
            {
                var secondaryDescription = alphaOnly
                    ? RasterTexture(
                        width: width,
                        height: height,
                        flags: 0)
                    : RasterTexture(
                        width: textureWidth,
                        height: 1,
                        flags: depthCoverage
                            ? (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL
                            : 0);

                secondaryDescription.Format = depthCoverage
                    ? HostTextureViewFormats.DepthStencilTypeless
                    : secondaryTextureFormat;

                secondaryDescription.DepthOrArraySize = alphaOnly
                    ? (ushort)2
                    : (ushort)1;

                if (depthCoverage)
                {
                    var descriptorBytes = new ReadOnlySpan<byte>(
                        pointer: &secondaryView,
                        length: sizeof(D3D12_SHADER_RESOURCE_VIEW_DESC)).ToArray();

                    if (!HostTextureViewFormats.TryGetDepthPlaneShaderView(
                            storage: secondaryDescription,
                            descriptor: descriptorBytes,
                            viewFormat: out var viewFormat)
                        || viewFormat != secondaryTextureFormat)
                    {
                        throw new InvalidOperationException(
                            message: "Indexed UI depth-plane shader view was rejected.");
                    }

                    dsvHeap = CreateShaderViewHeap(
                        device: (nint)_host,
                        kind: (uint)D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_DSV);

                    RequireHostObject(
                        value: dsvHeap,
                        name: "indexed UI depth view heap");
                }

                CheckHostResult(
                    resultCode: CreateHostResource(
                        description: secondaryDescription,
                        heapKind: 1,
                        state: 0,
                        output: &secondaryTexture),
                    operation: "indexed UI secondary texture");

                RequireHostObject(
                    value: secondaryTexture,
                    name: "indexed UI secondary texture");
            }

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: rowPitch * height),
                    heapKind: 3,
                    state: CopyDestination,
                    output: &readback),
                operation: "batched indexed UI readback");

            RequireHostObject(
                value: texture,
                name: "batched indexed UI texture");

            RequireHostObject(
                value: output,
                name: "batched indexed UI target");

            RequireHostObject(
                value: readback,
                name: "batched indexed UI readback");

            rtvHeap = CreateShaderViewHeap(
                device: (nint)_host,
                kind: 2);

            if (usesSampler
                && !CreateIndexedUiHeap(
                    kind: 1,
                    count: 1,
                    heap: out samplerHeap))
            {
                throw new InvalidOperationException(message: "Batched indexed UI sampler heap creation failed.");
            }

            using var utility = AcquireUtilityContext(
                uploadBytes: (ulong)upload.Length,
                descriptorCount: (uint)IndexedUiCompiler.TextureCount(variant: variant),
                versioned: true);

            utility.PrepareVersionedUpload(data: upload);

            var commands = (ID3D12GraphicsCommandList*)utility.List;
            var textureHeap = (ID3D12DescriptorHeap*)utility.Heap;
            var samplerDescriptors = (ID3D12DescriptorHeap*)samplerHeap;
            var rtv = ((ID3D12DescriptorHeap*)rtvHeap)->GetCPUDescriptorHandleForHeapStart();
            var gpu = ((ID3D12Resource*)utility.Upload)->GetGPUVirtualAddress();

            if (rtv.ptr == 0 || gpu == 0 || (gpu & 255) != 0)
            {
                throw new InvalidOperationException(
                    message: "Batched indexed UI invalid target handle or upload address.");
            }

            if (usesSampler)
            {
                var sampler = new D3D12_SAMPLER_DESC
                {
                    AddressU = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
                    AddressV = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
                    AddressW = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
                    MaxAnisotropy = 1,
                    ComparisonFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_NEVER
                };

                _host->CreateSampler(
                    pDesc: &sampler,
                    DestDescriptor: samplerDescriptors->GetCPUDescriptorHandleForHeapStart());
            }

            _host->CreateRenderTargetView(
                pResource: (ID3D12Resource*)output,
                pDesc: null,
                DestDescriptor: rtv);

            var textureHandle = textureHeap->GetCPUDescriptorHandleForHeapStart();

            if (secondaryTexture != 0)
            {
                var secondaryHandle = textureHandle;

                var descriptorSize =
                    _host->GetDescriptorHandleIncrementSize(
                        DescriptorHeapType: D3D12_DESCRIPTOR_HEAP_TYPE
                            .D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);

                if (alphaOnly)
                {
                    var noiseView = new D3D12_SHADER_RESOURCE_VIEW_DESC
                    {
                        Format = DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT,
                        ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2DARRAY,
                        Shader4ComponentMapping = IndexedUiProbeComponentMapping
                    };

                    noiseView.Anonymous.Texture2DArray.MipLevels = 1;
                    noiseView.Anonymous.Texture2DArray.ArraySize = 2;

                    _host->CreateShaderResourceView(
                        pResource: (ID3D12Resource*)secondaryTexture,
                        pDesc: &noiseView,
                        DestDescriptor: secondaryHandle);

                    textureHandle.ptr += descriptorSize;
                }
                else
                {
                    secondaryHandle.ptr += descriptorSize;

                    if (dualTexture)
                    {
                        _host->CreateShaderResourceView(
                            pResource: (ID3D12Resource*)secondaryTexture,
                            pDesc: &secondaryView,
                            DestDescriptor: secondaryHandle);
                    }
                    else
                    {
                        _host->CreateShaderResourceView(
                            pResource: (ID3D12Resource*)secondaryTexture,
                            pDesc: null,
                            DestDescriptor: secondaryHandle);
                    }
                }

                if (depthCoverage)
                {
                    ClearIndexedUiProbeDepth(
                        list: utility.List,
                        resource: secondaryTexture,
                        viewHeap: dsvHeap);
                }
                else
                {
                    TransitionHostResource(
                        list: utility.List,
                        resource: secondaryTexture,
                        before: 0,
                        after: CopyDestination);

                    RecordHostTextureTransfer(
                        list: utility.List,
                        texture: secondaryTexture,
                        buffer: utility.Upload,
                        bufferBytes: (ulong)upload.Length,
                        footprint: new HostTextureTransferFootprint(
                            Subresource: 0,
                            Format: secondaryTextureFormat,
                            Width: alphaOnly
                                ? width
                                : (uint)textureWidth,
                            Height: alphaOnly
                                ? height
                                : 1U,
                            RowPitch: rowPitch,
                            Offset: secondaryTextureOffset),
                        upload: true);

                    TransitionHostResource(
                        list: utility.List,
                        resource: secondaryTexture,
                        before: CopyDestination,
                        after: 0x80);
                }
            }

            if (dualTexture)
            {
                var view = CreateIndexedUiProbeTextureView(format: textureFormat);

                _host->CreateShaderResourceView(
                    pResource: (ID3D12Resource*)texture,
                    pDesc: &view,
                    DestDescriptor: textureHandle);
            }
            else
            {
                _host->CreateShaderResourceView(
                    pResource: (ID3D12Resource*)texture,
                    pDesc: null,
                    DestDescriptor: textureHandle);
            }

            TransitionHostResource(
                list: utility.List,
                resource: texture,
                before: 0,
                after: CopyDestination);

            RecordHostTextureTransfer(
                list: utility.List,
                texture: texture,
                buffer: utility.Upload,
                bufferBytes: (ulong)upload.Length,
                footprint: new HostTextureTransferFootprint(
                    Subresource: 0,
                    Format: textureFormat,
                    Width: (uint)textureWidth,
                    Height: 1,
                    RowPitch: rowPitch,
                    Offset: textureOffset),
                upload: true);

            TransitionHostResource(
                list: utility.List,
                resource: texture,
                before: CopyDestination,
                after: 0x80);

            TransitionHostResource(
                list: utility.List,
                resource: output,
                before: 0,
                after: 4);

            var clear = stackalloc float[4]
            {
                0,
                0,
                0,
                0
            };

            var heaps = stackalloc nint[2]
            {
                utility.Heap,
                samplerHeap
            };

            var viewport =
                new D3D12_VIEWPORT { Width = width, Height = height, MaxDepth = 1 };

            var scissor =
                new RECT { right = width, bottom = height };

            var vertices = new D3D12_VERTEX_BUFFER_VIEW
                { BufferLocation = gpu + vertexOffset, SizeInBytes = (uint)(8 * stride), StrideInBytes = (uint)stride };

            var indexView = new D3D12_INDEX_BUFFER_VIEW
            {
                BufferLocation = gpu + (uint)indexOffset, SizeInBytes = (uint)indices.Length * 2,
                Format = DXGI_FORMAT.DXGI_FORMAT_R16_UINT
            };

            commands->ClearRenderTargetView(
                RenderTargetView: rtv,
                ColorRGBA: clear,
                NumRects: 0,
                pRects: null);

            commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)pipeline);
            commands->SetGraphicsRootSignature(pRootSignature: (ID3D12RootSignature*)root);

            commands->SetDescriptorHeaps(
                NumDescriptorHeaps: usesSampler
                    ? 2U
                    : 1U,
                ppDescriptorHeaps: (ID3D12DescriptorHeap**)heaps);

            commands->SetGraphicsRootConstantBufferView(
                RootParameterIndex: 0,
                BufferLocation: gpu);

            commands->SetGraphicsRootConstantBufferView(
                RootParameterIndex: 1,
                BufferLocation: gpu + pixelConstantOffset);

            commands->SetGraphicsRootDescriptorTable(
                RootParameterIndex: 2,
                BaseDescriptor: textureHeap->GetGPUDescriptorHandleForHeapStart());

            if (usesSampler)
            {
                commands->SetGraphicsRootDescriptorTable(
                    RootParameterIndex: 3,
                    BaseDescriptor: samplerDescriptors->GetGPUDescriptorHandleForHeapStart());
            }

            commands->IASetPrimitiveTopology(PrimitiveTopology: (D3D_PRIMITIVE_TOPOLOGY)4);

            commands->IASetVertexBuffers(
                StartSlot: 0,
                NumViews: 1,
                pViews: &vertices);

            commands->IASetIndexBuffer(pView: &indexView);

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
                pDepthStencilDescriptor: null);

            commands->DrawIndexedInstanced(
                IndexCountPerInstance: (uint)indices.Length,
                InstanceCount: 1,
                StartIndexLocation: 0,
                BaseVertexLocation: 0,
                StartInstanceLocation: 0);

            commands->OMSetRenderTargets(
                NumRenderTargetDescriptors: 0,
                pRenderTargetDescriptors: null,
                RTsSingleHandleToDescriptorRange: false,
                pDepthStencilDescriptor: null);

            TransitionHostResource(
                list: utility.List,
                resource: output,
                before: 4,
                after: CopySource);

            RecordHostTextureTransfer(
                list: utility.List,
                texture: output,
                buffer: readback,
                bufferBytes: rowPitch * height,
                footprint: new HostTextureTransferFootprint(
                    Subresource: 0,
                    Format: colorFormat,
                    Width: width,
                    Height: height,
                    RowPitch: rowPitch,
                    Offset: 0),
                upload: false);

            utility.SubmitAndWait(queue: queue);

            if (alphaOnly)
            {
                var pixels =
                    ReadRasterPixels(
                        readback: readback,
                        width: width,
                        height: height,
                        pitch: rowPitch,
                        bytesPerPixel: 1);

                VerifyIndexedUiProbePixel(
                    actual: pixels.AsSpan(
                        start: width + 1,
                        length: 1),
                    expected: [64]);

                VerifyIndexedUiProbePixel(
                    actual: pixels.AsSpan(
                        start: width + 5,
                        length: 1),
                    expected: [96]);

                Console.WriteLine(
                    value: "[graphics-probe] Dithered indexed UI A8 GPU readback passed (two blended alpha values).");
            }
            else if (dualMask)
            {
                var pixels = ReadRasterPixels(
                    readback: readback,
                    width: width,
                    height: height,
                    pitch: rowPitch);

                VerifyIndexedUiProbePixel(
                    actual: pixels.AsSpan(
                        start: (width + 1) * 4,
                        length: 4),
                    expected: [64, 128, 192, 192]);

                VerifyIndexedUiProbePixel(
                    actual: pixels.AsSpan(
                        start: (width + 5) * 4,
                        length: 4),
                    expected: [64, 128, 192, 32]);

                Console.WriteLine(
                    value:
                    "[graphics-probe] Dual-alpha indexed UI transform rows and mask binding passed GPU readback.");
            }
            else if (dualTexture)
            {
                const int bytesPerTexel = 4;
                const int matchingAboveThreshold = 1;
                const int matchingAtThreshold = 3;
                const int nonmatchingAboveThreshold = 5;
                const int matchingBelowThreshold = 7;

                var pixels = ReadRasterPixels(
                    readback: readback,
                    width: width,
                    height: height,
                    pitch: rowPitch);

                var identityOpacity = coveredOpacity == IndexedUiCoverageParameters.IdentityOpacity;

                var aboveThresholdAlpha = identityOpacity
                    ? byte.MaxValue
                    : (byte)64;

                VerifyIndexedUiProbePixel(
                    actual: pixels.AsSpan(
                        start: (width + matchingAboveThreshold) * bytesPerTexel,
                        length: bytesPerTexel),
                    expected: [64, 128, 192, aboveThresholdAlpha]);

                VerifyIndexedUiProbePixel(
                    actual: pixels.AsSpan(
                        start: (width + matchingAtThreshold) * bytesPerTexel,
                        length: bytesPerTexel),
                    expected: [64, 128, 192, 255]);

                VerifyIndexedUiProbePixel(
                    actual: pixels.AsSpan(
                        start: (width + nonmatchingAboveThreshold) * bytesPerTexel,
                        length: bytesPerTexel),
                    expected: [255, 64, 128, 128]);

                VerifyIndexedUiProbePixel(
                    actual: pixels.AsSpan(
                        start: (width + matchingBelowThreshold) * bytesPerTexel,
                        length: bytesPerTexel),
                    expected: [255, 64, 128, 128]);

                Console.WriteLine(
                    value: identityOpacity
                        ? "[graphics-probe] Batched dual-texture indexed UI identity opacity passed GPU readback."
                        : depthCoverage
                            ? "[graphics-probe] Batched dual-texture indexed UI depth-plane GPU readback passed (packed selection, depth threshold, two batches)."
                            : "[graphics-probe] Batched dual-texture indexed UI GPU readback passed (packed selection, coverage threshold, two batches).");
            }
            else
            {
                var pixels = ReadRasterPixels(
                    readback: readback,
                    width: width,
                    height: height,
                    pitch: rowPitch);

                VerifyIndexedUiProbePixel(
                    actual: pixels.AsSpan(
                        start: (width + 1) * 4,
                        length: 4),
                    expected: [64, 128, 192, 64]);

                VerifyIndexedUiProbePixel(
                    actual: pixels.AsSpan(
                        start: (width + 5) * 4,
                        length: 4),
                    expected: [255, 64, 128, 96]);

                Console.WriteLine(
                    value:
                    "[graphics-probe] Batched indexed UI GPU readback passed (two batch selectors and two mask alphas).");
            }
        }
        finally
        {
            ReleaseHostObject(value: dsvHeap);
            ReleaseHostObject(value: samplerHeap);
            ReleaseHostObject(value: rtvHeap);
            ReleaseHostObject(value: readback);
            ReleaseHostObject(value: output);
            ReleaseHostObject(value: secondaryTexture);
            ReleaseHostObject(value: texture);
        }
    }

    private static void ClearIndexedUiProbeDepth(
        nint list,
        nint resource,
        nint viewHeap)
    {
        const uint depthWrite = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE;
        const uint pixelShaderResource = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
        const D3D12_CLEAR_FLAGS clearDepth = D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_DEPTH;
        const int thresholdTexel = 1;
        const int belowThresholdTexel = 3;

        var dsv = ((ID3D12DescriptorHeap*)viewHeap)->GetCPUDescriptorHandleForHeapStart();

        var view = new D3D12_DEPTH_STENCIL_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT_S8X24_UINT,
            ViewDimension = D3D12_DSV_DIMENSION.D3D12_DSV_DIMENSION_TEXTURE2D
        };

        _host->CreateDepthStencilView(
            pResource: (ID3D12Resource*)resource,
            pDesc: &view,
            DestDescriptor: dsv);

        var commands = (ID3D12GraphicsCommandList*)list;
        var atThreshold = new RECT { left = thresholdTexel, right = thresholdTexel + 1, bottom = 1 };
        var belowThreshold = new RECT { left = belowThresholdTexel, right = belowThresholdTexel + 1, bottom = 1 };

        TransitionHostResource(
            list: list,
            resource: resource,
            before: 0,
            after: depthWrite,
            subresource: HostTextureViewFormats.DepthPlaneSubresource);

        commands->ClearDepthStencilView(
            DepthStencilView: dsv,
            ClearFlags: clearDepth,
            Depth: IndexedUiProbeCoverageAboveThreshold,
            Stencil: 0,
            NumRects: 0,
            pRects: null);

        commands->ClearDepthStencilView(
            DepthStencilView: dsv,
            ClearFlags: clearDepth,
            Depth: IndexedUiProbeCoverageThreshold,
            Stencil: 0,
            NumRects: 1,
            pRects: &atThreshold);

        commands->ClearDepthStencilView(
            DepthStencilView: dsv,
            ClearFlags: clearDepth,
            Depth: IndexedUiProbeCoverageBelowThreshold,
            Stencil: 0,
            NumRects: 1,
            pRects: &belowThreshold);

        TransitionHostResource(
            list: list,
            resource: resource,
            before: depthWrite,
            after: pixelShaderResource,
            subresource: HostTextureViewFormats.DepthPlaneSubresource);
    }

    private static D3D12_SHADER_RESOURCE_VIEW_DESC CreateIndexedUiProbeTextureView(
        uint format)
    {
        var view = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = (DXGI_FORMAT)format,
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
            Shader4ComponentMapping = IndexedUiProbeComponentMapping
        };

        view.Anonymous.Texture2D.MipLevels = 1;

        return view;
    }

    private static void WriteIndexedUiDualTextureProbeInputs(
        Span<byte> upload,
        int pixelOffset,
        int selectionOffset,
        int width,
        int height,
        int textureWidth,
        float coveredOpacity)
    {
        const byte selectionLowByte = 64;
        const byte selectionHighByte = 128;
        const int selectionByteShift = 8;
        const int blueChannel = 2;
        const int alphaChannel = 3;
        const int nonmatchingSelectionTexel = 2;

        ReadOnlySpan<float> pixel =
        [
            IndexedUiProbeCoverageThreshold, coveredOpacity,
            selectionLowByte | (selectionHighByte << selectionByteShift), 0, width, height, textureWidth, 1
        ];

        MemoryMarshal
            .AsBytes(span: pixel)
            .CopyTo(destination: upload[pixelOffset..]);

        var selection = upload.Slice(
            start: selectionOffset,
            length: textureWidth * sizeof(uint));

        for (var texel = 0; texel < textureWidth; texel++)
        {
            var selectionTexel = selection.Slice(
                start: texel * sizeof(uint),
                length: sizeof(uint));

            selectionTexel[index: blueChannel] = selectionLowByte;

            selectionTexel[index: alphaChannel] = texel == nonmatchingSelectionTexel
                ? (byte)0
                : selectionHighByte;
        }
    }

    private static void WriteIndexedUiDualTextureProbeBatch(
        Span<float> batch,
        float clipX,
        bool multiplyColor)
    {
        WriteIndexedUiProbeBatchColor(
            batch: batch,
            multiplyColor: multiplyColor);

        batch[index: 8] = 0.5f;
        batch[index: 11] = clipX;
        batch[index: 13] = 1;
    }

    private static void WriteIndexedUiProbeBatch(
        Span<float> batch,
        float clipX,
        bool multiplyColor)
    {
        WriteIndexedUiProbeBatchColor(
            batch: batch,
            multiplyColor: multiplyColor);

        batch[index: 8] = 0.5f;
        batch[index: 11] = 0.5f;
        batch[index: 15] = 0.5f;
        batch[index: 16] = 0.5f;
        batch[index: 19] = clipX;
        batch[index: 21] = 1;
    }

    private static void WriteIndexedUiProbeBatchColor(
        Span<float> batch,
        bool multiplyColor)
    {
        if (multiplyColor)
        {
            batch
                .Slice(
                    start: 4,
                    length: 4)
                .Fill(value: 1);
        }
        else
        {
            batch[index: 0] = 1;
            batch[index: 1] = 0.25f;
            batch[index: 2] = 0.5f;
            batch[index: 7] = 1;
        }
    }

    private static void VerifyIndexedUiProbePixel(
        ReadOnlySpan<byte> actual,
        ReadOnlySpan<byte> expected)
    {
        for (var channel = 0; channel < expected.Length; channel++)
        {
            if (Math.Abs(value: actual[index: channel] - expected[index: channel]) > 1)
            {
                throw new InvalidOperationException(
                    message:
                    $"Indexed UI readback mismatch: got {Convert.ToHexString(bytes: actual)}, expected {Convert.ToHexString(bytes: expected)}.");
            }
        }
    }
}
