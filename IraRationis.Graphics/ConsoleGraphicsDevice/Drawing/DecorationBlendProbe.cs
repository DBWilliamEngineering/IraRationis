/*
 * @file DecorationBlendProbe.cs
 * @description Checks authored two-layer blend pixels with the production DecorationBlend pipeline.
 * @author Damon William
 * @date 2026-12-02
 */

using System.Buffers.Binary;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Shaders.Raster;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int BlendProbeTargetExtent = 4;
    private const int BlendProbeTargetMip = 1;
    private const int BlendProbeDrawExtent = BlendProbeTargetExtent >> BlendProbeTargetMip;
    private const int BlendProbeMipCount = 2;
    private const int BlendProbeChannels = 4;
    private const DXGI_FORMAT BlendProbeLinearFormat = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;
    private const DXGI_FORMAT BlendProbeSrgbFormat = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;

    private static void VerifyDecorationBlendGpu(nint queue)
    {
        var pipeline = DecorationBlendPipeline.Value;

        RequireHostObject(pipeline.Root, "decoration blend probe root");
        RequireHostObject(pipeline.Pipeline, "decoration blend probe pipeline");

        nint white = 0;
        nint blue = 0;
        nint primary = 0;
        nint secondary = 0;
        nint targets = 0;
        nint samplers = 0;
        nint readback = 0;

        try
        {
            white = CreateDecorationBlendProbeTexture(1, 1, BlendProbeLinearFormat);
            blue = CreateDecorationBlendProbeTexture(1, 1, BlendProbeLinearFormat);
            primary = CreateDecorationBlendProbeTexture(BlendProbeTargetExtent, BlendProbeMipCount, BlendProbeSrgbFormat);
            secondary = CreateDecorationBlendProbeTexture(BlendProbeTargetExtent, BlendProbeMipCount, BlendProbeLinearFormat);

            const uint targetViewCount = 7;
            const D3D12_DESCRIPTOR_HEAP_TYPE targetHeapType = D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV;

            targets = CreateEntityMaskProbeHeap(targetHeapType, targetViewCount);

            var first = ((ID3D12DescriptorHeap*)targets)->GetCPUDescriptorHandleForHeapStart();
            var stride = _host->GetDescriptorHandleIncrementSize(targetHeapType);
            Span<D3D12_CPU_DESCRIPTOR_HANDLE> views = stackalloc D3D12_CPU_DESCRIPTOR_HANDLE[(int)targetViewCount];

            for (var slot = 0; slot < views.Length; slot++)
            {
                views[slot] = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = first.ptr + (nuint)slot * stride };
            }

            WriteDecorationBlendProbeTarget(white, BlendProbeLinearFormat, 0, views[0]);
            WriteDecorationBlendProbeTarget(blue, BlendProbeLinearFormat, 0, views[1]);
            WriteDecorationBlendProbeTarget(primary, BlendProbeSrgbFormat, 0, views[2]);
            WriteDecorationBlendProbeTarget(primary, BlendProbeSrgbFormat, BlendProbeTargetMip, views[3]);
            WriteDecorationBlendProbeTarget(0, BlendProbeLinearFormat, 0, views[4]);
            WriteDecorationBlendProbeTarget(secondary, BlendProbeLinearFormat, 0, views[5]);
            WriteDecorationBlendProbeTarget(secondary, BlendProbeLinearFormat, BlendProbeTargetMip, views[6]);

            using var utility = AcquireUtilityContext(DecorationBlendCompiler.UploadBytes, DecorationBlendCompiler.DescriptorCount);

            if (!CreateIndexedUiHeap((uint)D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_SAMPLER,
                    DecorationBlendCompiler.DescriptorCount, out samplers))
            {
                throw new InvalidOperationException("Decoration blend probe sampler heap creation failed.");
            }

            MapPlanarColorUpload(utility.Upload, PackDecorationBlendProbeMaterials());
            WriteDecorationBlendProbeInputs(utility.Heap, samplers, white, blue);

            var whiteColor = stackalloc float[] { 1, 1, 1, 1 };
            var blueColor = stackalloc float[] { 0, 0, 1, 1 };
            var sentinel = stackalloc float[] { 0, 0, 0, 1 };

            ClearDecorationBlendProbeTarget(utility.List, white, views[0], 0, whiteColor, AtlasShaderRead);
            ClearDecorationBlendProbeTarget(utility.List, blue, views[1], 0, blueColor, AtlasShaderRead);
            ClearDecorationBlendProbeTarget(utility.List, primary, views[2], 0, sentinel, ColorPassCommonState);
            ClearDecorationBlendProbeTarget(utility.List, secondary, views[5], 0, sentinel, ColorPassCommonState);

            ReadOnlySpan<ColorPassAttachment> attachments =
            [
                new(0, primary, views[3].ptr, BlendProbeTargetMip, false),
                new(0, 0, views[4].ptr, 0, false),
                new(0, secondary, views[6].ptr, BlendProbeTargetMip, false)
            ];
            var viewport = new D3D12_VIEWPORT
                { Width = BlendProbeDrawExtent, Height = BlendProbeDrawExtent, MaxDepth = 1 };
            var scissor = new RECT { right = BlendProbeDrawExtent, bottom = BlendProbeDrawExtent };

            RecordDecorationMaterialDraw(utility, (ID3D12DescriptorHeap*)samplers, attachments, viewport, scissor, blend: true);

            var footprints = stackalloc D3D12_PLACED_SUBRESOURCE_FOOTPRINT[2 * BlendProbeMipCount];
            var bytes = PlanDecorationBlendProbeReadback(primary, 0, footprints);

            bytes = PlanDecorationBlendProbeReadback(secondary, bytes, footprints + BlendProbeMipCount);

            const uint readbackHeap = (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK;

            CheckHostResult(CreateHostResource(HostBufferDescription(bytes), readbackHeap, CopyDestination, &readback),
                "decoration blend probe readback");
            RequireHostObject(readback, "decoration blend probe readback");

            TransitionHostResource(utility.List, primary, ColorPassCommonState, CopySource);
            TransitionHostResource(utility.List, secondary, ColorPassCommonState, CopySource);

            for (var mip = 0; mip < BlendProbeMipCount; mip++)
            {
                var commands = (ID3D12GraphicsCommandList*)utility.List;

                CopyEntityMaskProbePlane(commands, primary, (uint)mip, readback, footprints[mip]);
                CopyEntityMaskProbePlane(commands, secondary, (uint)mip, readback, footprints[BlendProbeMipCount + mip]);
            }

            utility.SubmitAndWait(queue);
            VerifyDecorationBlendProbeReadback(readback, bytes, footprints);

            Console.WriteLine("[graphics-probe] Decoration blend two-layer primary and secondary mip pixels passed GPU readback.");
        }
        finally
        {
            ReleaseHostObject(readback);
            ReleaseHostObject(samplers);
            ReleaseHostObject(targets);
            ReleaseHostObject(secondary);
            ReleaseHostObject(primary);
            ReleaseHostObject(blue);
            ReleaseHostObject(white);
        }
    }

    private static byte[] PackDecorationBlendProbeMaterials()
    {
        const int layerCount = 2;
        const uint packedSecondary = 0x00400000;
        const uint red = 0xFF0000FF;
        const uint green = 0xFF00FF00;
        const uint yellow = 0xFF00FFFF;
        var constants = new byte[DecorationBlendCompiler.ConstantBytes];
        var materials = new byte[layerCount * DecorationBlendCompiler.MaterialBytes];
        var upload = new byte[DecorationBlendCompiler.UploadBytes];

        BinaryPrimitives.WriteUInt32LittleEndian(constants, layerCount);
        BinaryPrimitives.WriteUInt32LittleEndian(constants.AsSpan(0x10), BlendProbeDrawExtent);
        BinaryPrimitives.WriteUInt32LittleEndian(constants.AsSpan(0x40), DecorationBlendCompiler.SecondaryBaseDescriptor);
        BinaryPrimitives.WriteUInt32LittleEndian(constants.AsSpan(0x7C), layerCount);

        for (var index = 0; index < layerCount; index++)
        {
            var layer = materials.AsSpan(index * DecorationBlendCompiler.MaterialBytes, DecorationBlendCompiler.MaterialBytes);
            var primaryColor = index == 0 ? red : green;

            BinaryPrimitives.WriteUInt32LittleEndian(layer[0x24..], index == 0 ? yellow : red);
            BinaryPrimitives.WriteUInt32LittleEndian(layer[0x50..], packedSecondary);
            BinaryPrimitives.WriteUInt32LittleEndian(layer[0x60..], primaryColor);
            BinaryPrimitives.WriteUInt32LittleEndian(layer[0x64..], primaryColor);
            BinaryPrimitives.WriteUInt32LittleEndian(layer[0x68..], primaryColor);
            BinaryPrimitives.WriteSingleLittleEndian(layer[0xA0..], 1);
            BinaryPrimitives.WriteSingleLittleEndian(layer[0xAC..], index == 0 ? 1 : 0.5f);
            BinaryPrimitives.WriteSingleLittleEndian(layer[0xB4..], 1);
            BinaryPrimitives.WriteSingleLittleEndian(layer[0xBC..], 1);
            BinaryPrimitives.WriteSingleLittleEndian(layer[0xC8..], 1);
        }

        if (!DecorationBlendCompiler.TryPack(constants, materials, upload, out var layers, out _, out var secondary,
                out var reason) || layers != layerCount || secondary != DecorationBlendCompiler.SecondaryBaseDescriptor)
        {
            throw new InvalidOperationException($"Decoration blend probe fixture rejected: {reason}.");
        }

        return upload;
    }

    private static nint CreateDecorationBlendProbeTexture(int extent, ushort mips, DXGI_FORMAT format)
    {
        const uint defaultHeap = (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT;
        const uint renderTarget = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        var description = RasterTexture(extent, extent, renderTarget);
        nint resource = 0;

        description.Format = (uint)format;
        description.MipLevels = mips;

        var result = CreateHostResource(description, defaultHeap, ColorPassCommonState, &resource);

        if (result < 0)
        {
            ReleaseHostObject(resource);
            CheckHostResult(result, "decoration blend probe texture");
        }

        RequireHostObject(resource, "decoration blend probe texture");

        return resource;
    }

    private static void WriteDecorationBlendProbeTarget(nint resource, DXGI_FORMAT format, uint mip,
        D3D12_CPU_DESCRIPTOR_HANDLE descriptor)
    {
        var view = (RenderTargetClearView.SingleTexture with { Mip = mip }).CreateHostView((uint)format);

        _host->CreateRenderTargetView((ID3D12Resource*)resource, &view, descriptor);
    }

    private static void ClearDecorationBlendProbeTarget(nint list, nint resource, D3D12_CPU_DESCRIPTOR_HANDLE descriptor,
        uint mip, float* color, uint after)
    {
        TransitionHostResource(list, resource, ColorPassCommonState, ColorPassTargetState, mip);
        ((ID3D12GraphicsCommandList*)list)->ClearRenderTargetView(descriptor, color, 0, null);
        TransitionHostResource(list, resource, ColorPassTargetState, after, mip);
    }

    private static void WriteDecorationBlendProbeInputs(nint views, nint samplers, nint white, nint blue)
    {
        var texture = ((ID3D12DescriptorHeap*)views)->GetCPUDescriptorHandleForHeapStart();
        var filter = ((ID3D12DescriptorHeap*)samplers)->GetCPUDescriptorHandleForHeapStart();
        var viewStride = _host->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        var filterStride = _host->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_SAMPLER);
        var description = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = BlendProbeLinearFormat,
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
            Shader4ComponentMapping = 5768
        };
        var sampler = AtlasPointSampler();

        description.Anonymous.Texture2D.MipLevels = 1;

        for (var slot = 0; slot < DecorationBlendCompiler.DescriptorCount; slot++)
        {
            var resource = slot switch
            {
                DecorationBlendCompiler.SecondaryBaseDescriptor => blue,
                DecorationBlendCompiler.LayerDescriptorStart or DecorationBlendCompiler.LayerDescriptorStart + 1 => white,
                _ => 0
            };

            _host->CreateShaderResourceView((ID3D12Resource*)resource, &description, texture);
            _host->CreateSampler(&sampler, filter);
            texture.ptr += viewStride;
            filter.ptr += filterStride;
        }
    }

    private static ulong PlanDecorationBlendProbeReadback(nint resource, ulong start,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT* footprints)
    {
        const ulong alignment = D3D12.D3D12_TEXTURE_DATA_PLACEMENT_ALIGNMENT;
        var description = ((ID3D12Resource*)resource)->GetDesc();

        _host->GetCopyableFootprints(&description, 0, BlendProbeMipCount, start, footprints, null, null, null);

        var end = start;

        for (var mip = 0; mip < BlendProbeMipCount; mip++)
        {
            var footprint = footprints[mip];
            var extent = BlendProbeTargetExtent >> mip;

            if (footprint.Offset < end || footprint.Footprint.Width != extent || footprint.Footprint.Height != extent ||
                footprint.Footprint.RowPitch < extent * BlendProbeChannels)
            {
                throw new InvalidOperationException($"Decoration blend probe readback layout differs for mip {mip}.");
            }

            end = checked(footprint.Offset + (ulong)footprint.Footprint.RowPitch * (uint)extent);
        }

        return checked((end + alignment - 1) & ~(alignment - 1));
    }

    private static void VerifyDecorationBlendProbeReadback(nint readback, ulong bytes,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT* footprints)
    {
        var resource = (ID3D12Resource*)readback;
        var range = new D3D12_RANGE { End = checked((nuint)bytes) };
        void* mapped = null;

        CheckHostResult(resource->Map(0, &range, &mapped), "decoration blend probe readback map");

        try
        {
            if (mapped == null)
            {
                throw new InvalidOperationException("Decoration blend probe readback map returned null.");
            }

            for (var target = 0; target < 2; target++)
            {
                for (var mip = 0; mip < BlendProbeMipCount; mip++)
                {
                    ReadOnlySpan<byte> expected = mip == 0 ? [0, 0, 0, 255] :
                        target == 0 ? [188, 188, 0, 255] : [128, 0, 128, 255];
                    var extent = BlendProbeTargetExtent >> mip;
                    var footprint = footprints[target * BlendProbeMipCount + mip];

                    VerifyDecorationBlendProbePixels((byte*)mapped, footprint, extent, expected, target, mip);
                }
            }
        }
        finally
        {
            var written = default(D3D12_RANGE);

            resource->Unmap(0, &written);
        }
    }

    private static void VerifyDecorationBlendProbePixels(byte* mapped, D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint,
        int extent, ReadOnlySpan<byte> expected, int target, int mip)
    {
        const int channelTolerance = 1;

        for (var row = 0; row < extent; row++)
        {
            var pixels = EntityMaskProbeReadbackRow(mapped, footprint, row);

            for (var offset = 0; offset < extent * BlendProbeChannels; offset++)
            {
                if (Math.Abs(pixels[offset] - expected[offset % BlendProbeChannels]) > channelTolerance)
                {
                    throw new InvalidOperationException(
                        $"Decoration blend probe pixel differs: target={target * 2}, mip={mip}, row={row}, byte={offset}.");
                }
            }
        }
    }
}
