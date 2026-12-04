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

    private static void VerifyLightingLookupGpu(nint queue, nint allocator)
    {
        // This authored probe validates the entire RG UNORM PSO/RTV/copy/publication path.
        // It is not evidence of equivalence for a translated guest shader.
        var rgUnorm = new LightingLookupProgram(RgUnormFormatProbeIdentity, "RG UNORM format probe",
            "float2 main() : SV_Target0 { return float2(0.25f, 0.75f); }", 2);
        VerifyLightingLookupProgram(queue, allocator, rgUnorm, LightingLookupRgUnorm);

        foreach (var program in LightingLookupCompiler.PixelPrograms)
        {
            VerifyLightingLookupProgram(queue, allocator, program, GetLightingLookupFormat(program));

            if (program.Hash == LightingLookupCompiler.WeightedGgxHash)
            {
                VerifyLightingLookupProgram(queue, allocator, program, LightingLookupRg);
            }
            else if (SupportsLightingLookupFormat(program, LightingLookupRg))
            {
                throw new InvalidOperationException(
                    $"Lighting lookup {program.Name} accepted an unverified RG target.");
            }
        }
    }

    private static void VerifyLightingLookupProgram(nint queue, nint allocator, LightingLookupProgram program,
        uint format)
    {
        const int packedPixelBytes = sizeof(uint);
        const uint renderTarget = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        const uint renderTargetHeap = (uint)D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
        const uint readbackHeap = (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK;
        const int targetDescriptorWords = 6;

        var packed = format == LightingLookupRgb;
        var channels = format is LightingLookupRg or LightingLookupRgUnorm ? 2 : 4;
        const int extent = (int)MaximumLightingLookupExtent;
        var bytesPerPixel = packed ? packedPixelBytes : channels * sizeof(ushort);
        var pitch = D3D12.D3D12_TEXTURE_DATA_PITCH_ALIGNMENT;
        var rowPitch = (uint)((extent * bytesPerPixel + pitch - 1) & ~(pitch - 1));
        var bytes = (ulong)rowPitch * extent;
        var metadata = CreateLightingLookupProbeState(format);
        var otherFormat = packed ? LightingLookupRgba : LightingLookupRgb;

        if (!TryGetLightingLookupFormat(metadata, program, out var selected) || selected != format ||
            !HasLightingLookupState(metadata, format) || HasLightingLookupState(metadata, otherFormat) ||
            TryGetLightingLookupFormat(CreateLightingLookupProbeState(otherFormat), program, out _))
        {
            throw new InvalidOperationException($"Lighting lookup {program.Name} render format contract failed.");
        }

        var pipeline = CreateLightingLookupPipeline(metadata, program, format);
        nint guestList = 0, texture = 0, readback = 0;

        try
        {
            RequireHostObject(pipeline.Root, "lighting lookup probe root");
            RequireHostObject(pipeline.Pipeline, "lighting lookup probe PSO");
            var listId = HostListId;
            CheckHostResult(NewList(0, (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT,
                allocator, 0, &listId, &guestList), "lighting lookup probe command list");
            RequireHostObject(guestList, "lighting lookup probe command list");

            var description = RasterTexture(extent, extent, renderTarget);
            description.Format = format;
            texture = CreateTransferProbeResource(description);
            var descriptor = RenderTargetClearView.SingleTexture.CreateHostView(format);
            var token = stackalloc byte[(int)DescriptorStride(renderTargetHeap)];
            var handle = (ulong)(nuint)token;
            RecordDescriptor(ColorPassDescriptorKind, renderTargetHeap, handle, texture, 0, (uint*)&descriptor,
                targetDescriptorWords);

            Span<ColorPassAttachment> attachments = stackalloc ColorPassAttachment[1];

            if (!TryResolveColorPassAttachments(guestList, [handle], [(DXGI_FORMAT)format],
                    extent, extent, 0, 0, attachments, true) ||
                !attachments[0].CoversResource || attachments[0].Subresource != 0 ||
                !HostTextureViewFormats.IsSampledCompatible(description, format))
            {
                throw new InvalidOperationException($"Lighting lookup {program.Name} target or sampled view refused.");
            }

            CheckHostResult(CreateHostResource(HostBufferDescription(bytes), readbackHeap, CopyDestination, &readback),
                "lighting lookup probe readback");
            RequireHostObject(readback, "lighting lookup probe readback");
            var viewport = new D3D12_VIEWPORT { Width = extent, Height = extent, MaxDepth = 1 };
            var scissor = new RECT { right = extent, bottom = extent };
            var draw = new LightingLookupDraw(attachments[0], 0, viewport, scissor, pipeline.Root, pipeline.Pipeline,
                program.Name);
            var incompleteScissor = scissor;
            incompleteScissor.bottom--;

            if (!HasLightingLookupCoverage(viewport, scissor) || HasLightingLookupCoverage(viewport, incompleteScissor))
            {
                throw new InvalidOperationException("Lighting lookup partial coverage accepted.");
            }

            using var utility = AcquireUtilityContext(0, 0);
            RecordLightingLookupPass(utility.List, draw, CopySource);
            RecordHostTextureTransfer(utility.List, draw.Target.Host, readback, bytes,
                new HostTextureTransferFootprint(0, format, extent, extent, rowPitch, 0), false);
            TransitionHostResource(utility.List, draw.Target.Host, CopySource, ColorPassCommonState, 0);
            utility.SubmitAndWait(queue);
            VerifyLightingLookupPixels(readback, bytes, rowPitch, program, format);
            PublishLightingLookupCompletion(queue, draw);
            VerifyLightingLookupPublication(queue, draw);

            // Exercise the actual publication policy without changing the validated pixels.
            var diagnostic = draw with { Diagnostic = true };
            PublishLightingLookupCompletion(queue, diagnostic);
            var source = new TextureSource(0, 0, 18, draw.Target.Resource, draw.Target.ResourceGeneration, null);
            var binding = new PlanarColorTextureBinding(source, draw.Target.Host);

            if (GetSampledTextureReadiness(binding, queue) != SampledTextureReadiness.Diagnostic ||
                GetResourceWriterQueue(draw.Target.Resource) != 0)
            {
                throw new InvalidOperationException("Experimental lighting output escaped diagnostic publication.");
            }

            PublishLightingLookupCompletion(queue, draw);
            VerifyLightingLookupPublication(queue, draw);

            Console.WriteLine($"[graphics-probe] Lighting lookup {program.Name}: {extent}x{extent} " +
                              $"{(DXGI_FORMAT)format} numeric readback, live target and sampled ownership passed.");
        }
        finally
        {
            ReleaseHostObject(readback);
            ReleaseProbe(ref guestList);
            ReleaseProbe(ref texture);
            ReleaseHostObject(pipeline.Pipeline);
            ReleaseHostObject(pipeline.Root);
        }
    }

    private static GraphicsPipelineMetadata CreateLightingLookupProbeState(uint format)
    {
        var state = CreateEntityMaskHostState(null);
        var targets = new D3D12_RT_FORMAT_ARRAY { NumRenderTargets = 1 };
        targets.RTFormats[0] = (DXGI_FORMAT)format;
        var depth = new D3D12_DEPTH_STENCIL_DESC1
        {
            DepthFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_ALWAYS,
            FrontFace = state.DepthStencilState.FrontFace,
            BackFace = state.DepthStencilState.BackFace
        };

        return new GraphicsPipelineMetadata(0, [],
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
    }

    private static void VerifyLightingLookupPixels(nint readback, ulong bytes, uint pitch,
        LightingLookupProgram program, uint format)
    {
        var resource = (ID3D12Resource*)readback;
        var range = new D3D12_RANGE { End = (nuint)bytes };
        void* mapped = null;
        CheckHostResult(resource->Map(0, &range, &mapped), "lighting lookup probe map");

        try
        {
            if (mapped == null)
            {
                throw new InvalidOperationException("Lighting lookup readback map is null.");
            }

            if (format == LightingLookupRgb)
            {
                VerifyPackedLightingLookupPixels((byte*)mapped, pitch);
            }
            else if (format == LightingLookupRgUnorm && program.Hash == RgUnormFormatProbeIdentity)
            {
                VerifyRgUnormFormatPixels((byte*)mapped, pitch);
            }
            else if (format == LightingLookupRgUnorm)
            {
                throw new InvalidOperationException("Missing translated RG UNORM numerical reference.");
            }
            else
            {
                VerifyHalfLightingLookupPixels((byte*)mapped, pitch, program, format == LightingLookupRg ? 2 : 4);
            }
        }
        finally
        {
            var noWrite = default(D3D12_RANGE);
            resource->Unmap(0, &noWrite);
        }
    }

    private static void VerifyRgUnormFormatPixels(byte* data, uint pitch)
    {
        const int extent = (int)MaximumLightingLookupExtent;
        const int bytesPerPixel = 2 * sizeof(ushort);
        const int red = 16384;
        const int green = 49151;

        for (var row = 0; row < extent; row++)
        {
            var pixels = new ReadOnlySpan<byte>(data + row * pitch, extent * bytesPerPixel);

            for (var column = 0; column < extent; column++)
            {
                var pixel = pixels.Slice(column * bytesPerPixel, bytesPerPixel);
                var actualRed = BinaryPrimitives.ReadUInt16LittleEndian(pixel);
                var actualGreen = BinaryPrimitives.ReadUInt16LittleEndian(pixel[sizeof(ushort)..]);

                if (Math.Abs(actualRed - red) > 1 || Math.Abs(actualGreen - green) > 1)
                {
                    throw new InvalidOperationException(
                        $"RG UNORM format probe differs at ({column}, {row}): {actualRed}, {actualGreen}.");
                }
            }
        }
    }

    private static void VerifyPackedLightingLookupPixels(byte* data, uint pitch)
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

        foreach (var (column, row, pixel) in reference)
        {
            var actual = BinaryPrimitives.ReadUInt32LittleEndian(
                new ReadOnlySpan<byte>(data + row * pitch + column * sizeof(uint), sizeof(uint)));

            var redDifference = Math.Abs((int)(actual & redGreenMask) - (int)(pixel & redGreenMask));
            var greenDifference = Math.Abs((int)((actual >> greenShift) & redGreenMask) -
                                           (int)((pixel >> greenShift) & redGreenMask));
            var blueDifference = Math.Abs((int)(actual >> blueShift) - (int)(pixel >> blueShift));

            if (redDifference > maximumCodeDifference || greenDifference > maximumCodeDifference ||
                blueDifference > maximumCodeDifference)
            {
                throw new InvalidOperationException(
                    $"Lighting lookup Beckmann differs at ({column}, {row}). GPU=0x{actual:X8}, reference=0x{pixel:X8}.");
            }
        }
    }

    private static void VerifyHalfLightingLookupPixels(byte* data, uint pitch, LightingLookupProgram program,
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
            _ => throw new InvalidOperationException("Missing lighting lookup reference.")
        };

        for (var index = 0; index < coordinates.Length; index++)
        {
            var (column, row) = coordinates[index];
            var pixels = new ReadOnlySpan<byte>(data + row * pitch + column * pixelBytes, pixelBytes);

            for (var channel = 0; channel < channels; channel++)
            {
                var actual = BinaryPrimitives.ReadUInt16LittleEndian(pixels[(channel * sizeof(ushort))..]);
                var expected = (ushort)(reference[index] >> (channel * halfBits));

                if (!Half.IsFinite(BitConverter.UInt16BitsToHalf(actual)) ||
                    Math.Abs(actual - expected) > maximumCodeDifference)
                {
                    throw new InvalidOperationException($"Lighting lookup {program.Name} differs at ({column}, {row}), "
                                                        +
                                                        $"component={channel}. GPU=0x{actual:X4}, reference=0x{expected:X4}.");
                }
            }
        }
    }

    private static void VerifyLightingLookupPublication(nint queue, in LightingLookupDraw draw)
    {
        var source = new TextureSource(0, 0, 18, draw.Target.Resource, draw.Target.ResourceGeneration, null);
        var binding = new PlanarColorTextureBinding(source, draw.Target.Host);

        if (GetSampledTextureReadiness(binding, queue) != SampledTextureReadiness.Ready ||
            GetSampledTextureReadiness(binding, queue ^ 1) != SampledTextureReadiness.ForeignQueue)
        {
            throw new InvalidOperationException($"Lighting lookup {draw.ProgramName} sampled ownership differs.");
        }
    }
}
