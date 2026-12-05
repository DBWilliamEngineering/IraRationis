/*
 * @file SeparableFilterProbe.cs
 * @description Replays captured filter shaders with authored mip data and compares GPU pixels with a CPU reference.
 * @author Damon William
 * @date 2026-12-04
 * @details Exercises both axes, alpha weighting, bilinear edges, and mip-local publication on the real GPU.
 */

using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Raster.SeparableFilter;
using IraRationis.Shaders.Raster.SeparableFilter.Models;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int FilterProbeExtent = 4;
    private const uint FilterProbeMip = 1;
    private const uint FilterProbeTitleMip = 3;
    private const int FilterProbePixelBytes = 4;
    private const int FilterProbePitch = D3D12.D3D12_TEXTURE_DATA_PITCH_ALIGNMENT;
    private const int FilterProbeTransferBytes = FilterProbeExtent * FilterProbePitch;
    private const int FilterProbeTapCount = 2;
    private const float FilterProbeTapWeight = 0.25f;
    private const float FilterProbeOuterOffset = 1.5f;
    private const int FilterProbeTolerance = 2;

    private static void VerifySeparableFilterReplay(nint queue, nint allocator)
    {
        var directory = Environment.GetEnvironmentVariable("IRX_SEPARABLE_FILTER_FIXTURES");

        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        var vertex = ReadFilterProbeStage(directory, "3E607B165AA5", 1);
        var state = new List<PipelineStateRecord>();

        foreach (var path in Directory.EnumerateFiles(directory, "pso-*.bin"))
        {
            var parts = Path.GetFileNameWithoutExtension(path).Split('-');

            if (parts.Length != 3
                || !uint.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var kind) ||
                state.Count >= 8 || new FileInfo(path).Length > 512)
            {
                throw new InvalidDataException("Filter probe PSO record is invalid.");
            }

            state.Add(new PipelineStateRecord(kind, File.ReadAllBytes(path)));
        }

        // The captured shader inventory contains no decoded PSO records for these variants.
        // Use the already verified authored depthless state when the local fixture set has none.
        if (state.Count == 0)
        {
            state = CreateLightingLookupProbeState(FilterSrgb).State;
            Console.WriteLine("[graphics-probe] Filter replay uses authored depthless PSO state, not captured state.");
        }

        var rootBytes = ReadFilterProbeFile(directory, "root-14619793F5B2*.bin", MaximumRootSignatureBytes);
        nint root = 0;

        try
        {
            var id = RootSignatureId;
            delegate* unmanaged[Stdcall]<nint, uint, byte*, nuint, Guid*, nint*, int> createRoot = &CreateRootSignature;

            fixed (byte* bytes = rootBytes)
            {
                CheckHostResult(createRoot(0, 0, bytes, (nuint)rootBytes.Length, &id, &root),
                    "filter probe guest root");
            }

            RequireHostObject(root, "filter probe guest root");
            ReadOnlySpan<(string Pixel, bool Vertical, bool AlphaWeighted)> fixtures =
            [
                ("39D4F7E50FBA", false, true), ("5C3C242CFB21", true, true),
                ("E6FC56F4448F", false, false), ("7FE573CD95D1", true, false)
            ];

            foreach (var fixture in fixtures)
            {
                var stage = ReadFilterProbeStage(directory, fixture.Pixel, 2);
                VerifyFilterMipPixels(queue, allocator, root, vertex, stage, state, fixture.Vertical,
                    fixture.AlphaWeighted, false);
                VerifyFilterMipPixels(queue, allocator, root, vertex, stage, state, fixture.Vertical,
                    fixture.AlphaWeighted, true);

                if (fixture.AlphaWeighted)
                {
                    VerifyFilterMipPixels(queue, allocator, root, vertex, stage, state, fixture.Vertical,
                        fixture.AlphaWeighted, ordinary: !fixture.Vertical, mip: FilterProbeTitleMip);
                }
            }
        }
        finally
        {
            ReleaseProbe(ref root);
        }

        Console.WriteLine("[graphics-probe] Separable filter mip-3 readback passed for both axes with mip-local publication.");
        Console.WriteLine(
            "[graphics-probe] Separable filter replay passed for four captured shaders, both SRV forms, offset views, empty count contracts, sRGB mip views, bilinear pixels, and alpha weighting.");
    }

    private static PipelineShader ReadFilterProbeStage(string directory, string identity, uint stage)
    {
        var bytes = ReadFilterProbeFile(directory, identity + "*.cdxil", SeparableFilterCompiler.MaximumContainerBytes);
        var hash = Convert.ToHexString(SHA256.HashData(bytes));

        if (!hash.StartsWith(identity, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Filter shader fixture identity differs.");
        }

        return new PipelineShader(stage, hash, new ComputeShaderContainer(bytes));
    }

    private static byte[] ReadFilterProbeFile(string directory, string pattern, int maximumBytes)
    {
        var path = Directory.EnumerateFiles(directory, pattern).Single();
        var file = new FileInfo(path);

        if (file.Length is <= 0 || file.Length > maximumBytes)
        {
            throw new InvalidDataException($"Filter probe fixture has an invalid extent: {file.Name}");
        }

        return File.ReadAllBytes(path);
    }

    private static void VerifyFilterMipPixels(nint queue, nint allocator, nint root, PipelineShader vertex,
        PipelineShader pixel, List<PipelineStateRecord> stateRecords, bool vertical, bool alphaWeighted, bool ordinary,
        uint mip = FilterProbeMip)
    {
        const uint RenderTargetFlag = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        const uint RenderTargetHeapKind = (uint)D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
        const int SrvWords = 10;
        const int RtvWords = 6;
        var baseExtent = FilterProbeExtent << (int)mip;
        var description = RasterTexture(baseExtent, baseExtent, RenderTargetFlag);
        description.Format = FilterSrgb;
        description.MipLevels = (ushort)(mip + 1);
        nint source = 0, destination = 0, list = 0, readback = 0, pipeline = 0, tapObject = 0;
        Span<byte> pixels = stackalloc byte[FilterProbeTransferBytes];
        pixels.Clear();

        for (var row = 0; row < FilterProbeExtent; row++)
        {
            for (var column = 0; column < FilterProbeExtent; column++)
            {
                var index = row * FilterProbePitch + column * FilterProbePixelBytes;
                pixels[index] = (byte)(45 + column * 37);
                pixels[index + 1] = (byte)(32 + row * 46);
                pixels[index + 2] = (byte)(38 + (row + column) * 19);
                pixels[index + 3] = (byte)(29 + (column + row * 2) * 21);
            }
        }

        try
        {
            var pipelineId = PipelineId;

            fixed (byte* vertexBytes = vertex.Container.Bytes)
            fixed (byte* pixelBytes = pixel.Container.Bytes)
            {
                ReadOnlySpan<ShaderBytecode> bytecode =
                [
                    new() { Code = vertexBytes, Size = (nuint)vertex.Container.Bytes.Length },
                    new() { Code = pixelBytes, Size = (nuint)pixel.Container.Bytes.Length }
                ];
                CheckHostResult(StoreGraphicsPipeline(root, bytecode, [vertex.Stage, pixel.Stage], stateRecords, true,
                    true, &pipelineId, &pipeline), "filter probe guest pipeline");
            }

            RequireHostObject(pipeline, "filter probe guest pipeline");
            source = CreateTransferProbeResource(description);
            destination = CreateTransferProbeResource(description);
            var id = HostListId;
            CheckHostResult(NewList(0, (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT,
                allocator, 0, &id, &list), "filter probe command list");
            RequireHostObject(list, "filter probe command list");
            CheckHostResult(MaterializeHostResource(source, out var sourceHost), "filter probe source");
            RequireHostObject(sourceHost, "filter probe source");

            var footprint = new HostTextureTransferFootprint(mip, FilterUnorm, FilterProbeExtent,
                FilterProbeExtent, FilterProbePitch, 0);
            var stackDescriptors = stackalloc byte[128];
            var baseHandle = (ulong)(nuint)stackDescriptors;
            var imageHandle = baseHandle + DescriptorStride(0);
            var cbvHandle = imageHandle + DescriptorStride(0);
            var srv = new D3D12_SHADER_RESOURCE_VIEW_DESC
            {
                Format = (DXGI_FORMAT)FilterSrgb, Shader4ComponentMapping = DefaultFilterComponentMapping,
                ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D
            };
            srv.Anonymous.Texture2D = new D3D12_TEX2D_SRV { MostDetailedMip = mip, MipLevels = 1 };
            RecordDescriptor(18, 0, imageHandle, source, 0, (uint*)&srv, SrvWords);

            var targetToken = stackalloc byte[(int)DescriptorStride(RenderTargetHeapKind)];
            var targetHandle = (ulong)(nuint)targetToken;
            var targetView = RenderTargetClearView.SingleTexture with { Mip = mip };
            var rtv = targetView.CreateHostView(FilterSrgb);
            RecordDescriptor(ColorPassDescriptorKind, RenderTargetHeapKind, targetHandle, destination, 0,
                (uint*)&rtv, RtvWords);
            var guestConstants = stackalloc uint[SeparableFilterProgram.MinimumGuestParameterBytes / sizeof(uint)];
            new Span<uint>(guestConstants, SeparableFilterProgram.MinimumGuestParameterBytes / sizeof(uint)).Clear();
            guestConstants[vertical ? 1 : 0] = BitConverter.SingleToUInt32Bits(1.0f / FilterProbeExtent);
            guestConstants[SeparableFilterProgram.GuestCountOffset / sizeof(uint)] = FilterProbeTapCount;
            var constantsAddress = (ulong)(nuint)guestConstants;
            var cbv = stackalloc uint[3]
            {
                (uint)constantsAddress, (uint)(constantsAddress >> 32),
                SeparableFilterProgram.MinimumGuestParameterBytes
            };
            delegate* unmanaged[Stdcall]<nint, uint*, ulong, void> createCbv = &CreateCbv;
            createCbv(0, cbv, cbvHandle);

            // A nonzero FirstElement must select the actual two taps, not the sentinel record.
            var taps = stackalloc float[] { 127, 127, 0, FilterProbeTapWeight, FilterProbeOuterOffset, FilterProbeTapWeight };
            var tapResource = HostBufferDescription((FilterProbeTapCount + 1) * SeparableFilterProgram.TapBytes);
            var tapBytes = stackalloc byte[64];
            new Span<byte>(tapBytes, 64).Clear();
            var tapView = (D3D12_SHADER_RESOURCE_VIEW_DESC*)tapBytes;
            tapView->ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_BUFFER;
            tapView->Shader4ComponentMapping = DefaultFilterComponentMapping;
            tapView->Anonymous.Buffer.FirstElement = 1;
            tapView->Anonymous.Buffer.NumElements = FilterProbeTapCount;
            tapView->Anonymous.Buffer.StructureByteStride = SeparableFilterProgram.TapBytes;

            if (ordinary)
            {
                tapObject = CreateTransferProbeResource(tapResource);
                var storage = (ResourceObject*)tapObject;
                new ReadOnlySpan<float>(taps, 6).CopyTo(new Span<float>((void*)(nuint)storage->Address, 6));
                RecordDescriptor(OrdinaryFilterSrvKind, 0, baseHandle, tapObject, 0, (uint*)tapView, SrvWords);
            }
            else
            {
                *(ulong*)(tapBytes + PlacedViewAddressOffset) = (nuint)taps;
                delegate* unmanaged[Stdcall]<nint, uint*, uint*, ulong, void> createPlaced = &CreatePlacedSrv;
                createPlaced(0, (uint*)&tapResource, (uint*)tapBytes, baseHandle);
            }

            BindPipelineCore(list, pipeline);
            BindRootCore(list, root, false);
            BindTableCore(list, 0, baseHandle, false);
            var command = StateFor(list);
            command.Topology = (uint)D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST;
            command.Viewports =
                [new D3D12_VIEWPORT { Width = FilterProbeExtent, Height = FilterProbeExtent, MaxDepth = 1 }];
            command.Scissors = [new RECT { right = FilterProbeExtent, bottom = FilterProbeExtent }];
            BindRenderTargetsCore(list, 1, [targetHandle], false, null);
            delegate* unmanaged[Stdcall]<nint, uint, uint, uint, uint, void> dispatch = &DrawGuest;
            dispatch(list, 3, 1, 0, 0);

            if (command.MemoryBoundaries.Count != 1 || command.MemoryBoundaries[0].Copy?.SeparableFilter is not { } draw ||
                draw.SourceMip != mip || draw.Target.Subresource != mip ||
                GetColorSubresourceWriter(destination, mip) != 0 || GetColorSubresourceWriter(source, mip) != 0)
            {
                throw new InvalidOperationException("Filter did not record an ordered mip draw.");
            }

            Span<byte> invalidUpload = stackalloc byte[SeparableFilterProgram.HostUploadBytes];
            guestConstants[SeparableFilterProgram.GuestCountOffset / sizeof(uint)] = FilterProbeTapCount + 1;

            if (TryGatherFilterUpload(draw, invalidUpload, out _))
            {
                throw new InvalidOperationException("Filter accepted a count beyond the placed tap view.");
            }

            // The native empty path reads only the signed count. Neither tap metadata
            // nor the positive-path LOD word is required to gather its upload.
            var savedToken = *(DescriptorToken*)stackDescriptors;
            *(DescriptorToken*)stackDescriptors = default;
            cbv[2] = FilterCountPrefix;
            createCbv(0, cbv, cbvHandle);
            guestConstants[SeparableFilterProgram.GuestCountOffset / sizeof(uint)] = 0;
            if (!TryGatherFilterUpload(draw, invalidUpload, out var emptyCount, out var emptyFailure) || emptyCount != 0)
            {
                throw new InvalidOperationException($"Filter empty-count contract failed: {emptyFailure}");
            }

            guestConstants[SeparableFilterProgram.GuestCountOffset / sizeof(uint)] = unchecked((uint)-1);
            if (!TryGatherFilterUpload(draw, invalidUpload, out emptyCount) || emptyCount != 0)
            {
                throw new InvalidOperationException("Filter signed negative count contract failed.");
            }

            guestConstants[SeparableFilterProgram.GuestCountOffset / sizeof(uint)] = FilterProbeTapCount;
            if (TryGatherFilterUpload(draw, invalidUpload, out _))
            {
                throw new InvalidOperationException("Filter accepted a short positive-count CBV.");
            }

            *(DescriptorToken*)stackDescriptors = savedToken;
            cbv[2] = SeparableFilterProgram.MinimumGuestParameterBytes;
            createCbv(0, cbv, cbvHandle);
            WriteFilterProbeMip(queue, source, sourceHost, pixels, footprint);
            delegate* unmanaged[Stdcall]<nint, int> close = &CloseList;
            CheckHostResult(close(list), "filter probe close");
            SubmitWithCommandMemory(queue, list, Host(list));

            for (var candidateMip = 0U; candidateMip < description.MipLevels; candidateMip++)
            {
                var expectedWriter = candidateMip == mip ? queue : 0;

                if (GetColorSubresourceWriter(source, candidateMip) != expectedWriter ||
                    GetColorSubresourceWriter(destination, candidateMip) != expectedWriter)
                {
                    throw new InvalidOperationException(
                        $"Filter mip {mip} published an unexpected writer for mip {candidateMip}.");
                }
            }

            CheckHostResult(CreateHostResource(HostBufferDescription(FilterProbeTransferBytes),
                (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK, CopyDestination, &readback), "filter probe readback");
            RequireHostObject(readback, "filter probe readback");

            using var utility = AcquireUtilityContext(0, 0);
            TransitionHostResource(utility.List, draw.Target.Host, 0, CopySource, mip);
            RecordHostTextureTransfer(utility.List, draw.Target.Host, readback, FilterProbeTransferBytes, footprint,
                false);
            TransitionHostResource(utility.List, draw.Target.Host, CopySource, 0, mip);
            utility.SubmitAndWait(queue);
            VerifyFilterReference(pixels,
                ReadRasterPixels(readback, FilterProbeExtent, FilterProbeExtent, FilterProbePitch), vertical,
                alphaWeighted, mip);
        }
        finally
        {
            ReleaseHostObject(readback);
            ReleaseProbe(ref list);
            ReleaseProbe(ref pipeline);
            ReleaseProbe(ref destination);
            ReleaseProbe(ref source);
            ReleaseProbe(ref tapObject);
        }
    }

    private static void WriteFilterProbeMip(nint queue, nint source, nint host, ReadOnlySpan<byte> pixels,
        HostTextureTransferFootprint footprint)
    {
        using var utility = AcquireUtilityContext(FilterProbeTransferBytes, 0);
        MapPlanarColorUpload(utility.Upload, pixels);
        TransitionHostResource(utility.List, host, 0, CopyDestination, footprint.Subresource);
        RecordHostTextureTransfer(utility.List, host, utility.Upload, FilterProbeTransferBytes, footprint, true);
        TransitionHostResource(utility.List, host, CopyDestination, 0, footprint.Subresource);
        utility.SubmitAndWait(queue);
        PublishCompleteColorMip(queue, source, footprint.Subresource);
    }

    private static void VerifyFilterReference(ReadOnlySpan<byte> input, ReadOnlySpan<byte> output, bool vertical,
        bool alphaWeighted, uint mip)
    {
        for (var row = 0; row < FilterProbeExtent; row++)
        {
            for (var column = 0; column < FilterProbeExtent; column++)
            {
                var center = ApplyFilterProbeAlpha(ReadFilterProbePixel(input, column, row), alphaWeighted);
                var positive =
                    ReadFilterProbeSample(input, column, row, FilterProbeOuterOffset, vertical, alphaWeighted);
                var negative =
                    ReadFilterProbeSample(input, column, row, -FilterProbeOuterOffset, vertical, alphaWeighted);
                var sum = (center + center + positive + negative) * FilterProbeTapWeight;

                if (alphaWeighted)
                {
                    sum = new Vector4(sum.X / sum.W, sum.Y / sum.W, sum.Z / sum.W, sum.W);
                }
                else
                {
                    sum.W = 1;
                }

                var offset = (row * FilterProbeExtent + column) * FilterProbePixelBytes;

                for (var channel = 0; channel < FilterProbePixelBytes; channel++)
                {
                    var component = Math.Clamp(sum[channel], 0, 1);
                    var encoded = channel == 3 ? component : EncodeFilterProbeSrgb(component);
                    var expected = (int)MathF.Round(encoded * byte.MaxValue);

                    if (Math.Abs(output[offset + channel] - expected) > FilterProbeTolerance)
                    {
                        throw new InvalidOperationException(
                            $"Filter mip {mip}, pixel ({column},{row}) channel {channel}: got {output[offset + channel]}, expected {expected}; vertical={vertical}, weighted={alphaWeighted}.");
                    }
                }
            }
        }
    }

    private static Vector4 ReadFilterProbeSample(ReadOnlySpan<byte> source, int column, int row, float offset,
        bool vertical, bool alphaWeighted)
    {
        var integer = (int)MathF.Floor(offset);
        var fraction = offset - integer;
        var sampleColumn = vertical ? column : column + integer;
        var sampleRow = vertical ? row + integer : row;
        var first = ReadFilterProbePixel(source, sampleColumn, sampleRow);
        var second = ReadFilterProbePixel(source, sampleColumn + (vertical ? 0 : 1), sampleRow + (vertical ? 1 : 0));

        return ApplyFilterProbeAlpha(Vector4.Lerp(first, second, fraction), alphaWeighted);
    }

    private static Vector4 ApplyFilterProbeAlpha(Vector4 color, bool alphaWeighted)
    {
        return alphaWeighted ? new Vector4(color.X * color.W, color.Y * color.W, color.Z * color.W, color.W) : color;
    }

    private static Vector4 ReadFilterProbePixel(ReadOnlySpan<byte> source, int column, int row)
    {
        var index = Math.Clamp(row, 0, FilterProbeExtent - 1) * FilterProbePitch +
                    Math.Clamp(column, 0, FilterProbeExtent - 1) * FilterProbePixelBytes;
        var alpha = source[index + 3] / (float)byte.MaxValue;

        return new Vector4(DecodeFilterProbeSrgb(source[index]), DecodeFilterProbeSrgb(source[index + 1]),
            DecodeFilterProbeSrgb(source[index + 2]), alpha);
    }

    private static float DecodeFilterProbeSrgb(byte encoded)
    {
        var value = encoded / (float)byte.MaxValue;

        return value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
    }

    private static float EncodeFilterProbeSrgb(float value)
    {
        return value <= 0.0031308f ? value * 12.92f : 1.055f * MathF.Pow(value, 1.0f / 2.4f) - 0.055f;
    }
}
