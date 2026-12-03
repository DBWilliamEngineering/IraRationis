/*
 * @file DecorationFamilyProbe.cs
 * @description Verifies simultaneous color, normal, and material-channel writes at a selected mip.
 * @author Damon William
 * @date 2026-12-02
 */

using System.Buffers.Binary;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Shaders.Raster;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int FamilyProbeTargets = 3;
    private const byte FamilyProbeMask = (1 << FamilyProbeTargets) - 1;

    private static void VerifyDecorationFamilyGpu(nint queue)
    {
        VerifyDecorationFamilyGpu(queue, 1.0f, 0xFF0000FF, 0, false);
        VerifyDecorationFamilyGpu(queue, 0.5f, 0xFF0000FF, 188, false);
        VerifyDecorationFamilyGpu(queue, 1.5f, 0xFF8080FF, 137, false);
        VerifyDecorationFamilyGpu(queue, 1.0f, 0xFF0000FF, 0, true);
    }

    private static void VerifyDecorationFamilyGpu(nint queue, float saturationMultiplier, uint primaryColor,
        byte expectedGreenBlue, bool trailingMask)
    {
        const D3D12_DESCRIPTOR_HEAP_TYPE rtvHeap = D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
        const uint readbackHeap = (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK;
        nint views = 0;
        nint samplers = 0;
        nint readback = 0;
        Span<nint> textures = stackalloc nint[FamilyProbeTargets];
        Span<ColorPassAttachment> attachments = stackalloc ColorPassAttachment[FamilyProbeTargets];
        var footprints = stackalloc D3D12_PLACED_SUBRESOURCE_FOOTPRINT[FamilyProbeTargets * BlendProbeMipCount];
        textures.Clear();

        try
        {
            views = CreateEntityMaskProbeHeap(rtvHeap, FamilyProbeTargets * BlendProbeMipCount);

            using var utility = AcquireUtilityContext(DecorationPackedChannelsCompiler.UploadBytes,
                DecorationPackedChannelsCompiler.DescriptorCount);

            if (!CreateIndexedUiHeap((uint)D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_SAMPLER,
                    DecorationPackedChannelsCompiler.DescriptorCount, out samplers))
            {
                throw new InvalidOperationException("Decoration family probe sampler heap creation failed.");
            }

            MapPlanarColorUpload(utility.Upload,
                PackDecorationFamilyProbeMaterial(saturationMultiplier, primaryColor, trailingMask));
            WriteDecorationFamilyProbeInputs(utility.Heap, samplers);

            var descriptor = ((ID3D12DescriptorHeap*)views)->GetCPUDescriptorHandleForHeapStart();
            var stride = _host->GetDescriptorHandleIncrementSize(rtvHeap);
            var sentinel = stackalloc float[] { 0, 0, 0, 1 };
            var bytes = 0UL;

            for (var slot = 0; slot < FamilyProbeTargets; slot++)
            {
                var format = slot == 0 ? BlendProbeSrgbFormat : BlendProbeLinearFormat;
                var texture = CreateDecorationBlendProbeTexture(BlendProbeTargetExtent, BlendProbeMipCount, format);
                textures[slot] = texture;
                WriteDecorationBlendProbeTarget(texture, format, 0, descriptor);
                ClearDecorationBlendProbeTarget(utility.List, texture, descriptor, 0, sentinel, ColorPassCommonState);
                descriptor.ptr += stride;
                WriteDecorationBlendProbeTarget(texture, format, BlendProbeTargetMip, descriptor);
                attachments[slot] = new ColorPassAttachment(0, texture, descriptor.ptr, BlendProbeTargetMip, false);
                descriptor.ptr += stride;
                bytes = PlanDecorationBlendProbeReadback(texture, bytes, footprints + slot * BlendProbeMipCount);
            }

            var viewport = new D3D12_VIEWPORT
                { Width = BlendProbeDrawExtent, Height = BlendProbeDrawExtent, MaxDepth = 1 };
            var scissor = new RECT { right = BlendProbeDrawExtent, bottom = BlendProbeDrawExtent };
            RecordDecorationMaterialDraw(utility, (ID3D12DescriptorHeap*)samplers, attachments, viewport, scissor,
                DecorationMaterialPass.MaterialFamily, FamilyProbeMask);

            CheckHostResult(CreateHostResource(HostBufferDescription(bytes), readbackHeap, CopyDestination, &readback),
                "decoration family probe readback");
            RequireHostObject(readback, "decoration family probe readback");

            for (var slot = 0; slot < FamilyProbeTargets; slot++)
            {
                var texture = textures[slot];
                TransitionHostResource(utility.List, texture, ColorPassCommonState, CopySource);

                for (var mip = 0; mip < BlendProbeMipCount; mip++)
                {
                    CopyEntityMaskProbePlane((ID3D12GraphicsCommandList*)utility.List, texture, (uint)mip,
                        readback, footprints[slot * BlendProbeMipCount + mip]);
                }
            }

            utility.SubmitAndWait(queue);
            VerifyDecorationFamilyProbeReadback(readback, bytes, footprints, expectedGreenBlue, trailingMask);
            Console.WriteLine(
                $"[graphics-probe] Decoration material family color, normal, and channel mip readback passed; " +
                $"saturation={saturationMultiplier}; trailingMask={trailingMask}.");
        }
        finally
        {
            ReleaseHostObject(readback);
            ReleaseHostObject(samplers);
            ReleaseHostObject(views);

            foreach (var texture in textures)
            {
                ReleaseHostObject(texture);
            }
        }
    }

    private static byte[] PackDecorationFamilyProbeMaterial(float saturationMultiplier, uint primaryColor,
        bool trailingMask)
    {
        const int rangeEnd = 0x7C;
        const int flags = 0x50;
        const int opacity = 0xAC;
        const int saturation = 0xBC;
        const int packedColor = 0x04;
        const int packedNormal = 0x14;
        const int packedSecond = 0x24;
        const uint constantColor = 0x00100000;
        const uint constantNormal = 0x00200000;
        const uint constantSecond = 0x00400000;
        const uint bypassProjection = 0x40000000;
        const uint positiveZ = 0x00FF0000;
        const uint green = 0xFF00FF00;
        var constants = new byte[DecorationAtlasCompiler.ConstantBytes];
        var material = new byte[DecorationAtlasCompiler.MaterialBytes * (trailingMask ? 2 : 1)];
        var upload = new byte[DecorationPackedChannelsCompiler.UploadBytes];

        BinaryPrimitives.WriteUInt32LittleEndian(constants, trailingMask ? 2U : 1U);
        BinaryPrimitives.WriteUInt32LittleEndian(constants.AsSpan(rangeEnd), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(material.AsSpan(flags),
            constantColor | constantNormal | constantSecond | bypassProjection);
        BinaryPrimitives.WriteUInt32LittleEndian(material.AsSpan(packedColor), primaryColor);
        BinaryPrimitives.WriteUInt32LittleEndian(material.AsSpan(packedNormal), positiveZ);
        BinaryPrimitives.WriteUInt32LittleEndian(material.AsSpan(packedSecond), green);
        BinaryPrimitives.WriteSingleLittleEndian(material.AsSpan(opacity), 1);
        BinaryPrimitives.WriteSingleLittleEndian(material.AsSpan(saturation), saturationMultiplier);

        if (trailingMask)
        {
            // Null SRVs are deliberately installed by this probe; their alpha is zero.
            // An opaque, non-inverted mask must therefore suppress primary coverage.
            var mask = material.AsSpan(DecorationAtlasCompiler.MaterialBytes);
            BinaryPrimitives.WriteUInt32LittleEndian(mask[flags..],
                DecorationAtlasCompiler.FollowingMask | bypassProjection);
            BinaryPrimitives.WriteSingleLittleEndian(mask[opacity..], 1.0f);
        }

        if (!DecorationPackedChannelsCompiler.TryPack(constants, material, upload, FamilyProbeMask, out var begin,
                out var end, out var readsBase, out var reason) || begin != 0 || end != 1 || readsBase)
        {
            throw new InvalidOperationException($"Decoration family probe material refused: {reason}.");
        }

        return upload;
    }

    private static void WriteDecorationFamilyProbeInputs(nint views, nint samplers)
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

        for (var slot = 0; slot < DecorationPackedChannelsCompiler.DescriptorCount; slot++)
        {
            _host->CreateShaderResourceView(null, &description, texture);
            _host->CreateSampler(&sampler, filter);
            texture.ptr += viewStride;
            filter.ptr += filterStride;
        }
    }

    private static void VerifyDecorationFamilyProbeReadback(nint readback, ulong bytes,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT* footprints, byte expectedGreenBlue, bool trailingMask)
    {
        var resource = (ID3D12Resource*)readback;
        var range = new D3D12_RANGE { End = checked((nuint)bytes) };
        void* mapped = null;
        CheckHostResult(resource->Map(0, &range, &mapped), "decoration family probe map");

        try
        {
            if (mapped == null)
            {
                throw new InvalidOperationException("Decoration family probe readback returned null.");
            }

            for (var slot = 0; slot < FamilyProbeTargets; slot++)
            {
                ReadOnlySpan<byte> expected = slot switch
                {
                    0 when trailingMask => [0, 0, 0, 0],
                    0 => [255, expectedGreenBlue, expectedGreenBlue, 255],
                    1 => [128, 128, 255, 255],
                    _ => [0, 255, 0, 255]
                };

                VerifyDecorationBlendProbePixels((byte*)mapped, footprints[slot * BlendProbeMipCount],
                    BlendProbeTargetExtent, [0, 0, 0, 255], slot, 0);
                VerifyDecorationBlendProbePixels((byte*)mapped,
                    footprints[slot * BlendProbeMipCount + BlendProbeTargetMip],
                    BlendProbeDrawExtent, expected, slot, BlendProbeTargetMip);
            }
        }
        finally
        {
            var written = default(D3D12_RANGE);
            resource->Unmap(0, &written);
        }
    }
}
