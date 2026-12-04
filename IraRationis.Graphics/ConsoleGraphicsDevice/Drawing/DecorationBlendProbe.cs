/*
 * @file DecorationBlendProbe.cs
 * @description Checks authored color and normal pixels with the production decoration pipelines.
 * @author Damon William
 * @date 2026-12-02
 */

using System.Buffers.Binary;
using System.Numerics;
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

    private static void VerifyDecorationMaterialGpu(nint queue)
    {
        VerifyDecorationMaterialGpu(queue, DecorationMaterialPass.SparseBlend);
        VerifyDecorationMaterialGpu(queue, DecorationMaterialPass.SparseBlend, sampledSecondary: true);
        VerifyDecorationMaterialGpu(queue, DecorationMaterialPass.ColorAndNormal);
        VerifyDecorationMaterialGpu(queue, DecorationMaterialPass.ColorAndNormal, true);

        for (var mask = DecorationMaterialFamily.PrimaryOutput;
             mask <= DecorationMaterialFamily.MaximumOutputMask;
             mask += 2)
        {
            var pipeline = GetDecorationMaterialPipeline(DecorationMaterialPass.MaterialFamily, mask);

            RequireHostObject(pipeline.Root, $"decoration mask 0x{mask:X2} root");
            RequireHostObject(pipeline.Pipeline, $"decoration mask 0x{mask:X2} pipeline");
        }

        VerifyDecorationFamilyGpu(queue);
    }

    private static void VerifyDecorationMaterialGpu(nint queue, DecorationMaterialPass pass,
        bool texturedNormal = false, bool sampledSecondary = false)
    {
        var pipeline = GetDecorationMaterialPipeline(pass);
        var normal = pass == DecorationMaterialPass.ColorAndNormal;
        var secondarySlot = BitOperations.Log2(GetDecorationWritableSlots(pass));

        RequireHostObject(pipeline.Root, "decoration blend probe root");
        RequireHostObject(pipeline.Pipeline, "decoration blend probe pipeline");

        nint white = 0;
        nint primary = 0;
        nint secondary = 0;
        nint targets = 0;
        nint samplers = 0;
        nint readback = 0;

        try
        {
            white = CreateDecorationBlendProbeTexture(1, 1, BlendProbeLinearFormat);
            primary = CreateDecorationBlendProbeTexture(BlendProbeTargetExtent, BlendProbeMipCount,
                BlendProbeSrgbFormat);
            secondary = CreateDecorationBlendProbeTexture(BlendProbeTargetExtent, BlendProbeMipCount,
                BlendProbeLinearFormat);

            const uint targetViewCount = 6;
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
            WriteDecorationBlendProbeTarget(primary, BlendProbeSrgbFormat, 0, views[1]);
            WriteDecorationBlendProbeTarget(primary, BlendProbeSrgbFormat, BlendProbeTargetMip, views[2]);
            WriteDecorationBlendProbeTarget(0, BlendProbeLinearFormat, 0, views[3]);
            WriteDecorationBlendProbeTarget(secondary, BlendProbeLinearFormat, 0, views[4]);
            WriteDecorationBlendProbeTarget(secondary, BlendProbeLinearFormat, BlendProbeTargetMip, views[5]);

            using var utility = AcquireUtilityContext(DecorationBlendCompiler.UploadBytes,
                DecorationBlendCompiler.DescriptorCount);

            if (!CreateIndexedUiHeap((uint)D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_SAMPLER,
                    DecorationBlendCompiler.DescriptorCount, out samplers))
            {
                throw new InvalidOperationException("Decoration blend probe sampler heap creation failed.");
            }

            MapPlanarColorUpload(utility.Upload,
                normal ? PackDecorationNormalProbeMaterial(texturedNormal) : PackDecorationBlendProbeMaterials(sampledSecondary));
            WriteDecorationBlendProbeInputs(utility.Heap, samplers, white, normal, texturedNormal);

            var whiteColor = stackalloc float[] { 1, 1, 1, 1 };
            var sentinel = stackalloc float[] { 0, 0, 0, 1 };

            ClearDecorationBlendProbeTarget(utility.List, white, views[0], 0, whiteColor, AtlasShaderRead);
            ClearDecorationBlendProbeTarget(utility.List, primary, views[1], 0, sentinel, ColorPassCommonState);
            ClearDecorationBlendProbeTarget(utility.List, secondary, views[4], 0, sentinel, ColorPassCommonState);

            Span<ColorPassAttachment> attachments = stackalloc ColorPassAttachment[secondarySlot + 1];
            attachments[0] = new ColorPassAttachment(0, primary, views[2].ptr, BlendProbeTargetMip, false);

            for (var slot = 1; slot < secondarySlot; slot++)
            {
                attachments[slot] = new ColorPassAttachment(0, 0, views[3].ptr, 0, false);
            }

            attachments[secondarySlot] =
                new ColorPassAttachment(0, secondary, views[5].ptr, BlendProbeTargetMip, false);
            var viewport = new D3D12_VIEWPORT
                { Width = BlendProbeDrawExtent, Height = BlendProbeDrawExtent, MaxDepth = 1 };
            var scissor = new RECT { right = BlendProbeDrawExtent, bottom = BlendProbeDrawExtent };

            RecordDecorationMaterialDraw(utility, (ID3D12DescriptorHeap*)samplers, attachments, viewport, scissor,
                pass);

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
                CopyEntityMaskProbePlane(commands, secondary, (uint)mip, readback,
                    footprints[BlendProbeMipCount + mip]);
            }

            utility.SubmitAndWait(queue);
            VerifyDecorationBlendProbeReadback(readback, bytes, footprints, normal, texturedNormal, secondarySlot,
                sampledSecondary);

            Console.WriteLine($"[graphics-probe] {GetDecorationPassName(pass)} mip pixels passed GPU readback " +
                              $"(texturedNormal={texturedNormal}).");
        }
        finally
        {
            ReleaseHostObject(readback);
            ReleaseHostObject(samplers);
            ReleaseHostObject(targets);
            ReleaseHostObject(secondary);
            ReleaseHostObject(primary);
            ReleaseHostObject(white);
        }
    }

    private static byte[] PackDecorationNormalProbeMaterial(bool texturedNormal)
    {
        const uint layerCount = 1;
        const int mipExtentOffset = 0x10;
        const int materialEndOffset = 0x7C;
        const int primaryColorOffset = 0x04;
        const int packedNormalOffset = 0x14;
        const int materialFlagsOffset = 0x50;
        const int opacityOffset = 0xAC;
        const int saturationOffset = 0xBC;
        const int normalScaleXOffset = 0x110;
        const uint constantPrimaryColor = 0x00100000;
        const uint useNormalTexture = 0x00200000;
        const uint bypassProjection = 0x40000000;
        const uint opaqueRed = 0xFF0000FF;
        const uint flatNormal = 0x00FF0000;
        var constants = new byte[DecorationAtlasCompiler.ConstantBytes];
        var material = new byte[DecorationAtlasCompiler.MaterialBytes];
        var upload = new byte[DecorationAtlasCompiler.UploadBytes];
        var flags = constantPrimaryColor | bypassProjection | (texturedNormal ? useNormalTexture : 0U);

        BinaryPrimitives.WriteUInt32LittleEndian(constants, layerCount);
        BinaryPrimitives.WriteUInt32LittleEndian(constants.AsSpan(mipExtentOffset), BlendProbeDrawExtent);
        BinaryPrimitives.WriteUInt32LittleEndian(constants.AsSpan(materialEndOffset), layerCount);
        BinaryPrimitives.WriteUInt32LittleEndian(material.AsSpan(primaryColorOffset), opaqueRed);
        BinaryPrimitives.WriteUInt32LittleEndian(material.AsSpan(packedNormalOffset), flatNormal);
        BinaryPrimitives.WriteUInt32LittleEndian(material.AsSpan(materialFlagsOffset), flags);
        BinaryPrimitives.WriteSingleLittleEndian(material.AsSpan(opacityOffset), 1.0f);
        BinaryPrimitives.WriteSingleLittleEndian(material.AsSpan(saturationOffset), 1.0f);
        BinaryPrimitives.WriteSingleLittleEndian(material.AsSpan(normalScaleXOffset), texturedNormal ? 1.0f : 0.0f);

        if (!DecorationNormalCompiler.TryPack(constants, material, upload, out var begin, out var end, out _, out _,
                out var readsColor, out var readsNormal, out var reason) ||
            begin != 0 || end != layerCount || readsColor || readsNormal ||
            DecorationNormalCompiler.NeedsPrimaryTexture(material) ||
            DecorationNormalCompiler.NeedsNormalTexture(material) != texturedNormal)
        {
            throw new InvalidOperationException($"Decoration color/normal probe fixture rejected: {reason}.");
        }

        return upload;
    }

    private static byte[] PackDecorationBlendProbeMaterials(bool sampledSecondary)
    {
        const int layerCount = 2;
        const uint packedSecondary = 0x00400000;
        const uint inactiveNormalTexture = 0x00200000;
        const uint red = 0xFF0000FF;
        const uint green = 0xFF00FF00;
        const uint yellow = 0xFF00FFFF;
        var constants = new byte[DecorationBlendCompiler.ConstantBytes];
        var materials = new byte[layerCount * DecorationBlendCompiler.MaterialBytes];
        var upload = new byte[DecorationBlendCompiler.UploadBytes];

        BinaryPrimitives.WriteUInt32LittleEndian(constants, layerCount);
        BinaryPrimitives.WriteUInt32LittleEndian(constants.AsSpan(0x10), BlendProbeDrawExtent);
        BinaryPrimitives.WriteUInt32LittleEndian(constants.AsSpan(0x40),
            DecorationBlendCompiler.SecondaryBaseDescriptor);
        BinaryPrimitives.WriteUInt32LittleEndian(constants.AsSpan(0x7C), layerCount);

        for (var index = 0; index < layerCount; index++)
        {
            var layer = materials.AsSpan(index * DecorationBlendCompiler.MaterialBytes,
                DecorationBlendCompiler.MaterialBytes);
            var primaryColor = index == 0 ? red : green;

            BinaryPrimitives.WriteUInt32LittleEndian(layer[DecorationBlendCompiler.PrimaryTextureOffset..],
                (uint)(DecorationBlendCompiler.LayerDescriptorStart + index));
            BinaryPrimitives.WriteUInt32LittleEndian(layer[DecorationBlendCompiler.SecondaryTextureOffset..],
                DecorationBlendCompiler.LayerDescriptorStart + 1);
            BinaryPrimitives.WriteUInt32LittleEndian(layer[0x24..], index == 0 ? yellow : red);
            var flags = sampledSecondary && index == 1 ? 0U : packedSecondary;

            if (index == 1)
            {
                flags |= inactiveNormalTexture;
            }

            BinaryPrimitives.WriteUInt32LittleEndian(layer[0x50..], flags);
            BinaryPrimitives.WriteUInt32LittleEndian(layer[0x60..], primaryColor);
            BinaryPrimitives.WriteUInt32LittleEndian(layer[0x64..], primaryColor);
            BinaryPrimitives.WriteUInt32LittleEndian(layer[0x68..], primaryColor);
            BinaryPrimitives.WriteSingleLittleEndian(layer[0xA0..], 1);
            BinaryPrimitives.WriteSingleLittleEndian(layer[0xAC..], index == 0 ? 1 : 0.5f);
            BinaryPrimitives.WriteSingleLittleEndian(layer[0xB4..], 1);
            BinaryPrimitives.WriteSingleLittleEndian(layer[0xBC..], sampledSecondary && index == 1 ? 0 : 1);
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

    private static void ClearDecorationBlendProbeTarget(nint list, nint resource,
        D3D12_CPU_DESCRIPTOR_HANDLE descriptor,
        uint mip, float* color, uint after)
    {
        TransitionHostResource(list, resource, ColorPassCommonState, ColorPassTargetState, mip);
        ((ID3D12GraphicsCommandList*)list)->ClearRenderTargetView(descriptor, color, 0, null);
        TransitionHostResource(list, resource, ColorPassTargetState, after, mip);
    }

    private static void WriteDecorationBlendProbeInputs(nint views, nint samplers, nint white,
        bool normal, bool texturedNormal)
    {
        var texture = ((ID3D12DescriptorHeap*)views)->GetCPUDescriptorHandleForHeapStart();
        var filter = ((ID3D12DescriptorHeap*)samplers)->GetCPUDescriptorHandleForHeapStart();
        var viewStride =
            _host->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        var filterStride =
            _host->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_SAMPLER);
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
                DecorationNormalCompiler.LayerDescriptorStart + 1 when texturedNormal => white,
                DecorationBlendCompiler.LayerDescriptorStart or DecorationBlendCompiler.LayerDescriptorStart + 1
                    when !normal => white,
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
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT* footprints, bool normal, bool texturedNormal, int secondarySlot,
        bool sampledSecondary)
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

            ReadOnlySpan<byte> primary = normal ? [255, 0, 0, 255] : [188, 188, 0, 255];
            ReadOnlySpan<byte> secondary = normal ? [128, 128, 255, 255] : [255, 128, 0, 255];

            if (texturedNormal)
            {
                secondary = [255, 128, 255, 255];
            }

            if (sampledSecondary)
            {
                primary = [255, 188, 188, 255];
                secondary = [255, 255, 128, 255];
            }

            for (var target = 0; target < 2; target++)
            {
                var slot = target == 0 ? 0 : secondarySlot;
                var drawnPixel = target == 0 ? primary : secondary;

                for (var mip = 0; mip < BlendProbeMipCount; mip++)
                {
                    var expected = mip == 0 ? [0, 0, 0, 255] : drawnPixel;
                    var extent = BlendProbeTargetExtent >> mip;
                    var footprint = footprints[target * BlendProbeMipCount + mip];

                    VerifyDecorationBlendProbePixels((byte*)mapped, footprint, extent, expected, slot, mip);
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
                        $"Decoration blend probe pixel differs: target={target}, mip={mip}, row={row}, byte={offset}.");
                }
            }
        }
    }
}
