// /*
//  * @file LightingLookupProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\LightingLookupProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file LightingLookupProbe.cs
 * @description Verifies lighting lookup render targets, native-derived pixels and writer provenance.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Buffers.Binary;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Raster;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const string RgUnormFormatProbeIdentity = "IRX-RG-UNORM-FORMAT-PROBE";

    private static void VerifyLightingLookupGpu(
        nint queue,
        nint allocator)
    {
        // This authored probe validates the entire RG UNORM PSO/RTV/copy/publication path.
        // It is not evidence of equivalence for a translated guest shader.
        var rgUnorm = new LightingLookupProgram(
            Hash: RgUnormFormatProbeIdentity,
            Name: "RG UNORM format probe",
            PixelSource: "float2 main() : SV_Target0 { return float2(0.25f, 0.75f); }",
            ColorChannels: 2);

        VerifyLightingLookupProgram(
            queue: queue,
            allocator: allocator,
            program: rgUnorm,
            format: LightingLookupRgUnorm);

        foreach (var program in LightingLookupCompiler.PixelPrograms)
        {
            VerifyLightingLookupProgram(
                queue: queue,
                allocator: allocator,
                program: program,
                format: GetLightingLookupFormat(program: program));

            if (program.Hash == LightingLookupCompiler.WeightedGgxHash)
            {
                VerifyLightingLookupProgram(
                    queue: queue,
                    allocator: allocator,
                    program: program,
                    format: LightingLookupRg);
            }
            else if (SupportsLightingLookupFormat(
                         program: program,
                         format: LightingLookupRg))
            {
                throw new InvalidOperationException(
                    message: $"Lighting lookup {program.Name} accepted an unverified RG target.");
            }
        }
    }

    private static void VerifyLightingLookupProgram(
        nint queue,
        nint allocator,
        LightingLookupProgram program,
        uint format)
    {
        const int packedPixelBytes = sizeof(uint);
        const uint renderTarget = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        const uint renderTargetHeap = (uint)D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
        const uint readbackHeap = (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK;
        const int targetDescriptorWords = 6;

        var packed = format == LightingLookupRgb;

        var channels = format is LightingLookupRg or LightingLookupRgUnorm
            ? 2
            : 4;

        const int extent = (int)MaximumLightingLookupExtent;

        var bytesPerPixel = packed
            ? packedPixelBytes
            : channels * sizeof(ushort);

        var pitch = D3D12.D3D12_TEXTURE_DATA_PITCH_ALIGNMENT;
        var rowPitch = (uint)((extent * bytesPerPixel + pitch - 1) & ~(pitch - 1));
        var bytes = (ulong)rowPitch * extent;
        var metadata = CreateLightingLookupProbeState(format: format);

        var otherFormat = packed
            ? LightingLookupRgba
            : LightingLookupRgb;

        if (!TryGetLightingLookupFormat(
                metadata: metadata,
                program: program,
                format: out var selected)
            || selected != format
            || !HasLightingLookupState(
                metadata: metadata,
                format: format)
            || HasLightingLookupState(
                metadata: metadata,
                format: otherFormat)
            || TryGetLightingLookupFormat(
                metadata: CreateLightingLookupProbeState(format: otherFormat),
                program: program,
                format: out var _))
        {
            throw new InvalidOperationException(
                message: $"Lighting lookup {program.Name} render format contract failed.");
        }

        var pipeline = CreateLightingLookupPipeline(
            metadata: metadata,
            program: program,
            format: format);

        nint guestList = 0, texture = 0, readback = 0;

        try
        {
            RequireHostObject(
                value: pipeline.Root,
                name: "lighting lookup probe root");

            RequireHostObject(
                value: pipeline.Pipeline,
                name: "lighting lookup probe PSO");

            var listId = HostListId;

            CheckHostResult(
                resultCode: NewList(
                    nodes: 0,
                    kind: (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT,
                    allocator: allocator,
                    pipeline: 0,
                    iid: &listId,
                    output: &guestList),
                operation: "lighting lookup probe command list");

            RequireHostObject(
                value: guestList,
                name: "lighting lookup probe command list");

            var description = RasterTexture(
                width: extent,
                height: extent,
                flags: renderTarget);

            description.Format = format;
            texture = CreateTransferProbeResource(description: description);
            var descriptor = RenderTargetClearView.SingleTexture.CreateHostView(format: format);
            var token = stackalloc byte[(int)DescriptorStride(kind: renderTargetHeap)];
            var handle = (ulong)(nuint)token;

            RecordDescriptor(
                kind: ColorPassDescriptorKind,
                heapKind: renderTargetHeap,
                handle: handle,
                resource: texture,
                counter: 0,
                description: (uint*)&descriptor,
                words: targetDescriptorWords);

            Span<ColorPassAttachment> attachments = stackalloc ColorPassAttachment[1];

            if (!TryResolveColorPassAttachments(
                    list: guestList,
                    handles: [handle],
                    formats: [(DXGI_FORMAT)format],
                    width: extent,
                    height: extent,
                    excludedSource: 0,
                    excludedDepth: 0,
                    attachments: attachments,
                    allowMipViews: true)
                || !attachments[index: 0].CoversResource
                || attachments[index: 0].Subresource != 0
                || !HostTextureViewFormats.IsSampledCompatible(
                    guest: description,
                    format: format))
            {
                throw new InvalidOperationException(
                    message: $"Lighting lookup {program.Name} target or sampled view refused.");
            }

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: bytes),
                    heapKind: readbackHeap,
                    state: CopyDestination,
                    output: &readback),
                operation: "lighting lookup probe readback");

            RequireHostObject(
                value: readback,
                name: "lighting lookup probe readback");

            var viewport = new D3D12_VIEWPORT { Width = extent, Height = extent, MaxDepth = 1 };
            var scissor = new RECT { right = extent, bottom = extent };

            var draw = new LightingLookupDraw(
                Target: attachments[index: 0],
                VertexDescriptor: 0,
                Viewport: viewport,
                Scissor: scissor,
                Root: pipeline.Root,
                Pipeline: pipeline.Pipeline,
                ProgramName: program.Name);

            var incompleteScissor = scissor;
            incompleteScissor.bottom--;

            if (!HasLightingLookupCoverage(
                    viewport: viewport,
                    scissor: scissor)
                || HasLightingLookupCoverage(
                    viewport: viewport,
                    scissor: incompleteScissor))
            {
                throw new InvalidOperationException(message: "Lighting lookup partial coverage accepted.");
            }

            using var utility = AcquireUtilityContext(
                uploadBytes: 0,
                descriptorCount: 0);

            RecordLightingLookupPass(
                list: utility.List,
                draw: draw,
                destinationState: CopySource);

            RecordHostTextureTransfer(
                list: utility.List,
                texture: draw.Target.Host,
                buffer: readback,
                bufferBytes: bytes,
                footprint: new HostTextureTransferFootprint(
                    Subresource: 0,
                    Format: format,
                    Width: extent,
                    Height: extent,
                    RowPitch: rowPitch,
                    Offset: 0),
                upload: false);

            TransitionHostResource(
                list: utility.List,
                resource: draw.Target.Host,
                before: CopySource,
                after: ColorPassCommonState,
                subresource: 0);

            utility.SubmitAndWait(queue: queue);

            VerifyLightingLookupPixels(
                readback: readback,
                bytes: bytes,
                pitch: rowPitch,
                program: program,
                format: format);

            PublishLightingLookupCompletion(
                queue: queue,
                draw: draw);

            VerifyLightingLookupPublication(
                queue: queue,
                draw: draw);

            // Exercise the actual publication policy without changing the validated pixels.
            var diagnostic = draw with { Diagnostic = true };

            PublishLightingLookupCompletion(
                queue: queue,
                draw: diagnostic);

            var source = new TextureSource(
                Handle: 0,
                Token: 0,
                Kind: 18,
                Resource: draw.Target.Resource,
                Generation: draw.Target.ResourceGeneration,
                Description: null);

            var binding = new PlanarColorTextureBinding(
                Source: source,
                Host: draw.Target.Host);

            if (GetSampledTextureReadiness(
                    binding: binding,
                    queue: queue)
                != SampledTextureReadiness.Diagnostic
                || GetResourceWriterQueue(resource: draw.Target.Resource) != 0)
            {
                throw new InvalidOperationException(
                    message: "Experimental lighting output escaped diagnostic publication.");
            }

            PublishLightingLookupCompletion(
                queue: queue,
                draw: draw);

            VerifyLightingLookupPublication(
                queue: queue,
                draw: draw);

            Console.WriteLine(
                value: $"[graphics-probe] Lighting lookup {program.Name}: {extent}x{extent} "
                + $"{(DXGI_FORMAT)format} numeric readback, live target and sampled ownership passed.");
        }
        finally
        {
            ReleaseHostObject(value: readback);
            ReleaseProbe(value: ref guestList);
            ReleaseProbe(value: ref texture);
            ReleaseHostObject(value: pipeline.Pipeline);
            ReleaseHostObject(value: pipeline.Root);
        }
    }

    private static GraphicsPipelineMetadata CreateLightingLookupProbeState(
        uint format)
    {
        var state = CreateEntityMaskHostState(root: null);
        var targets = new D3D12_RT_FORMAT_ARRAY { NumRenderTargets = 1 };
        targets.RTFormats[0] = (DXGI_FORMAT)format;

        var depth = new D3D12_DEPTH_STENCIL_DESC1
        {
            DepthFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_ALWAYS,
            FrontFace = state.DepthStencilState.FrontFace,
            BackFace = state.DepthStencilState.BackFace
        };

        return new GraphicsPipelineMetadata(
            Root: 0,
            Shaders: [],
            State:
            [
                CreateVertexFetchProbeRecord(
                    kind: 8,
                    payload: state.BlendState),
                CreateVertexFetchProbeRecord(
                    kind: 9,
                    payload: uint.MaxValue),
                CreateVertexFetchProbeRecord(
                    kind: 10,
                    payload: state.RasterizerState),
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

    private static void VerifyLightingLookupPixels(
        nint readback,
        ulong bytes,
        uint pitch,
        LightingLookupProgram program,
        uint format)
    {
        var resource = (ID3D12Resource*)readback;
        var range = new D3D12_RANGE { End = (nuint)bytes };
        void* mapped = null;

        CheckHostResult(
            resultCode: resource->Map(
                Subresource: 0,
                pReadRange: &range,
                ppData: &mapped),
            operation: "lighting lookup probe map");

        try
        {
            if (mapped == null)
            {
                throw new InvalidOperationException(message: "Lighting lookup readback map is null.");
            }

            if (format == LightingLookupRgb)
            {
                VerifyPackedLightingLookupPixels(
                    data: (byte*)mapped,
                    pitch: pitch);
            }
            else if (format == LightingLookupRgUnorm && program.Hash == RgUnormFormatProbeIdentity)
            {
                VerifyRgUnormFormatPixels(
                    data: (byte*)mapped,
                    pitch: pitch);
            }
            else if (format == LightingLookupRgUnorm)
            {
                throw new InvalidOperationException(message: "Missing translated RG UNORM numerical reference.");
            }
            else
            {
                VerifyHalfLightingLookupPixels(
                    data: (byte*)mapped,
                    pitch: pitch,
                    program: program,
                    channels: format == LightingLookupRg
                        ? 2
                        : 4);
            }
        }
        finally
        {
            var noWrite = default(D3D12_RANGE);

            resource->Unmap(
                Subresource: 0,
                pWrittenRange: &noWrite);
        }
    }

    private static void VerifyRgUnormFormatPixels(
        byte* data,
        uint pitch)
    {
        const int extent = (int)MaximumLightingLookupExtent;
        const int bytesPerPixel = 2 * sizeof(ushort);
        const int red = 16384;
        const int green = 49151;

        for (var row = 0; row < extent; row++)
        {
            var pixels = new ReadOnlySpan<byte>(
                pointer: data + row * pitch,
                length: extent * bytesPerPixel);

            for (var column = 0; column < extent; column++)
            {
                var pixel = pixels.Slice(
                    start: column * bytesPerPixel,
                    length: bytesPerPixel);

                var actualRed = BinaryPrimitives.ReadUInt16LittleEndian(source: pixel);
                var actualGreen = BinaryPrimitives.ReadUInt16LittleEndian(source: pixel[sizeof(ushort)..]);

                if (Math.Abs(value: actualRed - red) > 1 || Math.Abs(value: actualGreen - green) > 1)
                {
                    throw new InvalidOperationException(
                        message: $"RG UNORM format probe differs at ({column}, {row}): {actualRed}, {actualGreen}.");
                }
            }
        }
    }

    private static void VerifyPackedLightingLookupPixels(
        byte* data,
        uint pitch)
    {
        const int greenShift = 11;
        const int blueShift = 22;
        const uint redGreenMask = (1U << 11) - 1;
        const int maximumCodeDifference = 1;

        // Reference exports use native half RTZ followed by DXGI packed-float RTZ.
        ReadOnlySpan<(int Column, int Row, uint Pixel)> reference =
        [
            (1, 1, 0x4E1DFBBC), (0, 0, 0x415DCBB8), (255, 0, 0x771E0000),
            (127, 64, 0x769DFA83), (72, 120, 0x749DA2F7), (32, 181, 0x73DDC2E6),
            (250, 250, 0x731C087D), (0, 255, 0x781DFAC9), (255, 255, 0x72DBB850),
            (172, 214, 0x745D31BB), (63, 61, 0x73DDFB39)
        ];

        foreach ((var column, var row, var pixel) in reference)
        {
            var actual = BinaryPrimitives.ReadUInt32LittleEndian(
                source: new ReadOnlySpan<byte>(
                    pointer: data + row * pitch + column * sizeof(uint),
                    length: sizeof(uint)));

            var redDifference = Math.Abs(value: (int)(actual & redGreenMask) - (int)(pixel & redGreenMask));

            var greenDifference = Math.Abs(
                value: (int)((actual >> greenShift) & redGreenMask) - (int)((pixel >> greenShift) & redGreenMask));

            var blueDifference = Math.Abs(value: (int)(actual >> blueShift) - (int)(pixel >> blueShift));

            if (redDifference > maximumCodeDifference
                || greenDifference > maximumCodeDifference
                || blueDifference > maximumCodeDifference)
            {
                throw new InvalidOperationException(
                    message:
                    $"Lighting lookup Beckmann differs at ({column}, {row}). GPU=0x{actual:X8}, reference=0x{pixel:X8}.");
            }
        }
    }

    private static void VerifyHalfLightingLookupPixels(
        byte* data,
        uint pitch,
        LightingLookupProgram program,
        int channels)
    {
        var pixelBytes = channels * sizeof(ushort);
        const int halfBits = 16;
        const int maximumCodeDifference = 1;

        ReadOnlySpan<(int Column, int Row)> coordinates =
        [
            (1, 1), (0, 0), (255, 0), (127, 64), (72, 120), (32, 181),
            (250, 250), (0, 255), (255, 255), (172, 214), (63, 61)
        ];

        // The reference executes the captured instruction stream on a scalar FP32 model,
        // then applies the native compressed export. Permit one half step for host math.
        ReadOnlySpan<ulong> reference = program.Hash switch
        {
            LightingLookupCompiler.WeightedGgxHash =>
            [
                0x3C0000001E003BC4, 0x3C00000018023BEC, 0x3C0000003BFB0000,
                0x3C000000381F27F7, 0x3C00000037112DE9, 0x3C00000037C72E05,
                0x3C0000003B3D088F, 0x3C00000038442D94, 0x3C0000003B4805A7,
                0x3C0000003A471C39, 0x3C0000003492328F
            ],
            LightingLookupCompiler.PhaseHash =>
            [
                0x314E30AB2FA32D17, 0x314E30AB2FA32D17, 0x2B8729582585073C,
                0x30D030242E7B2BB1, 0x325631A330AF2E62, 0x325531A730BA2E8D,
                0x39A2394C38B4362C, 0x315330B02FAD2D1F, 0x3E863E593E083D18,
                0x365935DE35243382, 0x318030D72FE82D39
            ],
            LightingLookupCompiler.GgxSheenHash =>
            [
                0x492627133BD33B95, 0x4BB720BF3B2D3B11, 0x00003B9F3BFF0000,
                0x2BEA3B493BE2283D, 0x35273A533AD52D1E, 0x38E339E83ABC2B01,
                0x31523995355603C0, 0x3B373C1A3B8B29C2, 0x313F397E34F40251,
                0x33C23A29385F1843, 0x33AA39E03BB132B9
            ],
            var _ => throw new InvalidOperationException(message: "Missing lighting lookup reference.")
        };

        for (var index = 0; index < coordinates.Length; index++)
        {
            (var column, var row) = coordinates[index: index];

            var pixels = new ReadOnlySpan<byte>(
                pointer: data + row * pitch + column * pixelBytes,
                length: pixelBytes);

            for (var channel = 0; channel < channels; channel++)
            {
                var actual = BinaryPrimitives.ReadUInt16LittleEndian(source: pixels[(channel * sizeof(ushort))..]);
                var expected = (ushort)(reference[index: index] >> (channel * halfBits));

                if (!Half.IsFinite(value: BitConverter.UInt16BitsToHalf(value: actual))
                    || Math.Abs(value: actual - expected) > maximumCodeDifference)
                {
                    throw new InvalidOperationException(
                        message: $"Lighting lookup {program.Name} differs at ({column}, {row}), "
                        + $"component={channel}. GPU=0x{actual:X4}, reference=0x{expected:X4}.");
                }
            }
        }
    }

    private static void VerifyLightingLookupPublication(
        nint queue,
        in LightingLookupDraw draw)
    {
        var source = new TextureSource(
            Handle: 0,
            Token: 0,
            Kind: 18,
            Resource: draw.Target.Resource,
            Generation: draw.Target.ResourceGeneration,
            Description: null);

        var binding = new PlanarColorTextureBinding(
            Source: source,
            Host: draw.Target.Host);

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
                message: $"Lighting lookup {draw.ProgramName} sampled ownership differs.");
        }
    }
}
