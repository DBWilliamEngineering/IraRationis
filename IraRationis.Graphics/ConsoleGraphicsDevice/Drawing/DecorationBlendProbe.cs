// /*
//  * @file DecorationBlendProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\DecorationBlendProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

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

    private static void VerifyDecorationMaterialGpu(
        nint queue)
    {
        VerifyDecorationMaterialGpu(
            queue: queue,
            pass: DecorationMaterialPass.SparseBlend);

        VerifyDecorationMaterialGpu(
            queue: queue,
            pass: DecorationMaterialPass.SparseBlend,
            sampledSecondary: true);

        VerifyDecorationMaterialGpu(
            queue: queue,
            pass: DecorationMaterialPass.ColorAndNormal);

        VerifyDecorationMaterialGpu(
            queue: queue,
            pass: DecorationMaterialPass.ColorAndNormal,
            texturedNormal: true);

        for (var mask = DecorationMaterialFamily.PrimaryOutput;
             mask <= DecorationMaterialFamily.MaximumOutputMask;
             mask += 2)
        {
            var pipeline = GetDecorationMaterialPipeline(
                pass: DecorationMaterialPass.MaterialFamily,
                familyMask: mask);

            RequireHostObject(
                value: pipeline.Root,
                name: $"decoration mask 0x{mask:X2} root");

            RequireHostObject(
                value: pipeline.Pipeline,
                name: $"decoration mask 0x{mask:X2} pipeline");
        }

        VerifyDecorationFamilyGpu(queue: queue);
    }

    private static void VerifyDecorationMaterialGpu(
        nint queue,
        DecorationMaterialPass pass,
        bool texturedNormal = false,
        bool sampledSecondary = false)
    {
        var pipeline = GetDecorationMaterialPipeline(pass: pass);
        var normal = pass == DecorationMaterialPass.ColorAndNormal;
        var secondarySlot = BitOperations.Log2(value: GetDecorationWritableSlots(pass: pass));

        RequireHostObject(
            value: pipeline.Root,
            name: "decoration blend probe root");

        RequireHostObject(
            value: pipeline.Pipeline,
            name: "decoration blend probe pipeline");

        nint white = 0;
        nint primary = 0;
        nint secondary = 0;
        nint targets = 0;
        nint samplers = 0;
        nint readback = 0;

        try
        {
            white = CreateDecorationBlendProbeTexture(
                extent: 1,
                mips: 1,
                format: BlendProbeLinearFormat);

            primary = CreateDecorationBlendProbeTexture(
                extent: BlendProbeTargetExtent,
                mips: BlendProbeMipCount,
                format: BlendProbeSrgbFormat);

            secondary = CreateDecorationBlendProbeTexture(
                extent: BlendProbeTargetExtent,
                mips: BlendProbeMipCount,
                format: BlendProbeLinearFormat);

            const uint targetViewCount = 6;
            const D3D12_DESCRIPTOR_HEAP_TYPE targetHeapType = D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV;

            targets = CreateEntityMaskProbeHeap(
                type: targetHeapType,
                count: targetViewCount);

            var first = ((ID3D12DescriptorHeap*)targets)->GetCPUDescriptorHandleForHeapStart();
            var stride = _host->GetDescriptorHandleIncrementSize(DescriptorHeapType: targetHeapType);
            Span<D3D12_CPU_DESCRIPTOR_HANDLE> views = stackalloc D3D12_CPU_DESCRIPTOR_HANDLE[(int)targetViewCount];

            for (var slot = 0; slot < views.Length; slot++)
            {
                views[index: slot] = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = first.ptr + (nuint)slot * stride };
            }

            WriteDecorationBlendProbeTarget(
                resource: white,
                format: BlendProbeLinearFormat,
                mip: 0,
                descriptor: views[index: 0]);

            WriteDecorationBlendProbeTarget(
                resource: primary,
                format: BlendProbeSrgbFormat,
                mip: 0,
                descriptor: views[index: 1]);

            WriteDecorationBlendProbeTarget(
                resource: primary,
                format: BlendProbeSrgbFormat,
                mip: BlendProbeTargetMip,
                descriptor: views[index: 2]);

            WriteDecorationBlendProbeTarget(
                resource: 0,
                format: BlendProbeLinearFormat,
                mip: 0,
                descriptor: views[index: 3]);

            WriteDecorationBlendProbeTarget(
                resource: secondary,
                format: BlendProbeLinearFormat,
                mip: 0,
                descriptor: views[index: 4]);

            WriteDecorationBlendProbeTarget(
                resource: secondary,
                format: BlendProbeLinearFormat,
                mip: BlendProbeTargetMip,
                descriptor: views[index: 5]);

            using var utility = AcquireUtilityContext(
                uploadBytes: DecorationBlendCompiler.UploadBytes,
                descriptorCount: DecorationBlendCompiler.DescriptorCount);

            if (!CreateIndexedUiHeap(
                    kind: (uint)D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_SAMPLER,
                    count: DecorationBlendCompiler.DescriptorCount,
                    heap: out samplers))
            {
                throw new InvalidOperationException(message: "Decoration blend probe sampler heap creation failed.");
            }

            MapPlanarColorUpload(
                host: utility.Upload,
                snapshot: normal
                    ? PackDecorationNormalProbeMaterial(texturedNormal: texturedNormal)
                    : PackDecorationBlendProbeMaterials(sampledSecondary: sampledSecondary));

            WriteDecorationBlendProbeInputs(
                views: utility.Heap,
                samplers: samplers,
                white: white,
                normal: normal,
                texturedNormal: texturedNormal);

            var whiteColor = stackalloc float[] { 1, 1, 1, 1 };
            var sentinel = stackalloc float[] { 0, 0, 0, 1 };

            ClearDecorationBlendProbeTarget(
                list: utility.List,
                resource: white,
                descriptor: views[index: 0],
                mip: 0,
                color: whiteColor,
                after: AtlasShaderRead);

            ClearDecorationBlendProbeTarget(
                list: utility.List,
                resource: primary,
                descriptor: views[index: 1],
                mip: 0,
                color: sentinel,
                after: ColorPassCommonState);

            ClearDecorationBlendProbeTarget(
                list: utility.List,
                resource: secondary,
                descriptor: views[index: 4],
                mip: 0,
                color: sentinel,
                after: ColorPassCommonState);

            Span<ColorPassAttachment> attachments = stackalloc ColorPassAttachment[secondarySlot + 1];

            attachments[index: 0] = new ColorPassAttachment(
                Resource: 0,
                Host: primary,
                Descriptor: views[index: 2].ptr,
                Subresource: BlendProbeTargetMip,
                CoversResource: false);

            for (var slot = 1; slot < secondarySlot; slot++)
            {
                attachments[index: slot] = new ColorPassAttachment(
                    Resource: 0,
                    Host: 0,
                    Descriptor: views[index: 3].ptr,
                    Subresource: 0,
                    CoversResource: false);
            }

            attachments[index: secondarySlot] =
                new ColorPassAttachment(
                    Resource: 0,
                    Host: secondary,
                    Descriptor: views[index: 5].ptr,
                    Subresource: BlendProbeTargetMip,
                    CoversResource: false);

            var viewport = new D3D12_VIEWPORT
                { Width = BlendProbeDrawExtent, Height = BlendProbeDrawExtent, MaxDepth = 1 };

            var scissor = new RECT { right = BlendProbeDrawExtent, bottom = BlendProbeDrawExtent };

            RecordDecorationMaterialDraw(
                utility: utility,
                filters: (ID3D12DescriptorHeap*)samplers,
                attachments: attachments,
                viewport: viewport,
                scissor: scissor,
                pass: pass);

            var footprints = stackalloc D3D12_PLACED_SUBRESOURCE_FOOTPRINT[2 * BlendProbeMipCount];

            var bytes = PlanDecorationBlendProbeReadback(
                resource: primary,
                start: 0,
                footprints: footprints);

            bytes = PlanDecorationBlendProbeReadback(
                resource: secondary,
                start: bytes,
                footprints: footprints + BlendProbeMipCount);

            const uint readbackHeap = (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK;

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: bytes),
                    heapKind: readbackHeap,
                    state: CopyDestination,
                    output: &readback),
                operation: "decoration blend probe readback");

            RequireHostObject(
                value: readback,
                name: "decoration blend probe readback");

            TransitionHostResource(
                list: utility.List,
                resource: primary,
                before: ColorPassCommonState,
                after: CopySource);

            TransitionHostResource(
                list: utility.List,
                resource: secondary,
                before: ColorPassCommonState,
                after: CopySource);

            for (var mip = 0; mip < BlendProbeMipCount; mip++)
            {
                var commands = (ID3D12GraphicsCommandList*)utility.List;

                CopyEntityMaskProbePlane(
                    commands: commands,
                    resource: primary,
                    plane: (uint)mip,
                    readback: readback,
                    footprint: footprints[mip]);

                CopyEntityMaskProbePlane(
                    commands: commands,
                    resource: secondary,
                    plane: (uint)mip,
                    readback: readback,
                    footprint: footprints[BlendProbeMipCount + mip]);
            }

            utility.SubmitAndWait(queue: queue);

            VerifyDecorationBlendProbeReadback(
                readback: readback,
                bytes: bytes,
                footprints: footprints,
                normal: normal,
                texturedNormal: texturedNormal,
                secondarySlot: secondarySlot,
                sampledSecondary: sampledSecondary);

            Console.WriteLine(
                value: $"[graphics-probe] {GetDecorationPassName(pass: pass)} mip pixels passed GPU readback "
                + $"(texturedNormal={texturedNormal}).");
        }
        finally
        {
            ReleaseHostObject(value: readback);
            ReleaseHostObject(value: samplers);
            ReleaseHostObject(value: targets);
            ReleaseHostObject(value: secondary);
            ReleaseHostObject(value: primary);
            ReleaseHostObject(value: white);
        }
    }

    private static byte[] PackDecorationNormalProbeMaterial(
        bool texturedNormal)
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

        var flags = constantPrimaryColor
            | bypassProjection
            | (texturedNormal
                ? useNormalTexture
                : 0U);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants,
            value: layerCount);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants.AsSpan(start: mipExtentOffset),
            value: BlendProbeDrawExtent);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants.AsSpan(start: materialEndOffset),
            value: layerCount);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: material.AsSpan(start: primaryColorOffset),
            value: opaqueRed);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: material.AsSpan(start: packedNormalOffset),
            value: flatNormal);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: material.AsSpan(start: materialFlagsOffset),
            value: flags);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: material.AsSpan(start: opacityOffset),
            value: 1.0f);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: material.AsSpan(start: saturationOffset),
            value: 1.0f);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: material.AsSpan(start: normalScaleXOffset),
            value: texturedNormal
                ? 1.0f
                : 0.0f);

        if (!DecorationNormalCompiler.TryPack(
                constants: constants,
                materials: material,
                upload: upload,
                begin: out var begin,
                end: out var end,
                baseColorIndex: out var _,
                baseNormalIndex: out var _,
                readsBaseColor: out var readsColor,
                readsBaseNormal: out var readsNormal,
                reason: out var reason)
            || begin != 0
            || end != layerCount
            || readsColor
            || readsNormal
            || DecorationNormalCompiler.NeedsPrimaryTexture(layer: material)
            || DecorationNormalCompiler.NeedsNormalTexture(layer: material) != texturedNormal)
        {
            throw new InvalidOperationException(message: $"Decoration color/normal probe fixture rejected: {reason}.");
        }

        return upload;
    }

    private static byte[] PackDecorationBlendProbeMaterials(
        bool sampledSecondary)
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

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants,
            value: layerCount);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants.AsSpan(start: 0x10),
            value: BlendProbeDrawExtent);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants.AsSpan(start: 0x40),
            value: DecorationBlendCompiler.SecondaryBaseDescriptor);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants.AsSpan(start: 0x7C),
            value: layerCount);

        for (var index = 0; index < layerCount; index++)
        {
            var layer = materials.AsSpan(
                start: index * DecorationBlendCompiler.MaterialBytes,
                length: DecorationBlendCompiler.MaterialBytes);

            var primaryColor = index == 0
                ? red
                : green;

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: layer[..],
                value: (uint)(DecorationBlendCompiler.LayerDescriptorStart + index));

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: layer[DecorationBlendCompiler.SecondaryTextureOffset..],
                value: DecorationBlendCompiler.LayerDescriptorStart + 1);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: layer[0x24..],
                value: index == 0
                    ? yellow
                    : red);

            var flags = sampledSecondary && index == 1
                ? 0U
                : packedSecondary;

            if (index == 1)
            {
                flags |= inactiveNormalTexture;
            }

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: layer[0x50..],
                value: flags);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: layer[0x60..],
                value: primaryColor);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: layer[0x64..],
                value: primaryColor);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: layer[0x68..],
                value: primaryColor);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: layer[0xA0..],
                value: 1);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: layer[0xAC..],
                value: index == 0
                    ? 1
                    : 0.5f);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: layer[0xB4..],
                value: 1);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: layer[0xBC..],
                value: sampledSecondary && index == 1
                    ? 0
                    : 1);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: layer[0xC8..],
                value: 1);
        }

        if (!DecorationBlendCompiler.TryPack(
                constants: constants,
                materials: materials,
                upload: upload,
                layerCount: out var layers,
                baseColorIndex: out var _,
                baseSecondaryIndex: out var secondary,
                reason: out var reason)
            || layers != layerCount
            || secondary != DecorationBlendCompiler.SecondaryBaseDescriptor)
        {
            throw new InvalidOperationException(message: $"Decoration blend probe fixture rejected: {reason}.");
        }

        return upload;
    }

    private static nint CreateDecorationBlendProbeTexture(
        int extent,
        ushort mips,
        DXGI_FORMAT format)
    {
        const uint defaultHeap = (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT;
        const uint renderTarget = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;

        var description = RasterTexture(
            width: extent,
            height: extent,
            flags: renderTarget);

        nint resource = 0;

        description.Format = (uint)format;
        description.MipLevels = mips;

        var result = CreateHostResource(
            description: description,
            heapKind: defaultHeap,
            state: ColorPassCommonState,
            output: &resource);

        if (result < 0)
        {
            ReleaseHostObject(value: resource);

            CheckHostResult(
                resultCode: result,
                operation: "decoration blend probe texture");
        }

        RequireHostObject(
            value: resource,
            name: "decoration blend probe texture");

        return resource;
    }

    private static void WriteDecorationBlendProbeTarget(
        nint resource,
        DXGI_FORMAT format,
        uint mip,
        D3D12_CPU_DESCRIPTOR_HANDLE descriptor)
    {
        var view = (RenderTargetClearView.SingleTexture with { Mip = mip }).CreateHostView(format: (uint)format);

        _host->CreateRenderTargetView(
            pResource: (ID3D12Resource*)resource,
            pDesc: &view,
            DestDescriptor: descriptor);
    }

    private static void ClearDecorationBlendProbeTarget(
        nint list,
        nint resource,
        D3D12_CPU_DESCRIPTOR_HANDLE descriptor,
        uint mip,
        float* color,
        uint after)
    {
        TransitionHostResource(
            list: list,
            resource: resource,
            before: ColorPassCommonState,
            after: ColorPassTargetState,
            subresource: mip);

        ((ID3D12GraphicsCommandList*)list)->ClearRenderTargetView(
            RenderTargetView: descriptor,
            ColorRGBA: color,
            NumRects: 0,
            pRects: null);

        TransitionHostResource(
            list: list,
            resource: resource,
            before: ColorPassTargetState,
            after: after,
            subresource: mip);
    }

    private static void WriteDecorationBlendProbeInputs(
        nint views,
        nint samplers,
        nint white,
        bool normal,
        bool texturedNormal)
    {
        var texture = ((ID3D12DescriptorHeap*)views)->GetCPUDescriptorHandleForHeapStart();
        var filter = ((ID3D12DescriptorHeap*)samplers)->GetCPUDescriptorHandleForHeapStart();

        var viewStride =
            _host->GetDescriptorHandleIncrementSize(
                DescriptorHeapType: D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);

        var filterStride =
            _host->GetDescriptorHandleIncrementSize(
                DescriptorHeapType: D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_SAMPLER);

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
                var _ => 0
            };

            _host->CreateShaderResourceView(
                pResource: (ID3D12Resource*)resource,
                pDesc: &description,
                DestDescriptor: texture);

            _host->CreateSampler(
                pDesc: &sampler,
                DestDescriptor: filter);

            texture.ptr += viewStride;
            filter.ptr += filterStride;
        }
    }

    private static ulong PlanDecorationBlendProbeReadback(
        nint resource,
        ulong start,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT* footprints)
    {
        const ulong alignment = D3D12.D3D12_TEXTURE_DATA_PLACEMENT_ALIGNMENT;
        var description = ((ID3D12Resource*)resource)->GetDesc();

        _host->GetCopyableFootprints(
            pResourceDesc: &description,
            FirstSubresource: 0,
            NumSubresources: BlendProbeMipCount,
            BaseOffset: start,
            pLayouts: footprints,
            pNumRows: null,
            pRowSizeInBytes: null,
            pTotalBytes: null);

        var end = start;

        for (var mip = 0; mip < BlendProbeMipCount; mip++)
        {
            var footprint = footprints[mip];
            var extent = BlendProbeTargetExtent >> mip;

            if (footprint.Offset < end
                || footprint.Footprint.Width != extent
                || footprint.Footprint.Height != extent
                || footprint.Footprint.RowPitch < extent * BlendProbeChannels)
            {
                throw new InvalidOperationException(
                    message: $"Decoration blend probe readback layout differs for mip {mip}.");
            }

            end = checked(footprint.Offset + (ulong)footprint.Footprint.RowPitch * (uint)extent);
        }

        return checked((end + alignment - 1) & ~(alignment - 1));
    }

    private static void VerifyDecorationBlendProbeReadback(
        nint readback,
        ulong bytes,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT* footprints,
        bool normal,
        bool texturedNormal,
        int secondarySlot,
        bool sampledSecondary)
    {
        var resource = (ID3D12Resource*)readback;
        var range = new D3D12_RANGE { End = checked((nuint)bytes) };
        void* mapped = null;

        CheckHostResult(
            resultCode: resource->Map(
                Subresource: 0,
                pReadRange: &range,
                ppData: &mapped),
            operation: "decoration blend probe readback map");

        try
        {
            if (mapped == null)
            {
                throw new InvalidOperationException(message: "Decoration blend probe readback map returned null.");
            }

            ReadOnlySpan<byte> primary = normal
                ? [255, 0, 0, 255]
                : [188, 188, 0, 255];

            ReadOnlySpan<byte> secondary = normal
                ? [128, 128, 255, 255]
                : [255, 128, 0, 255];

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
                var slot = target == 0
                    ? 0
                    : secondarySlot;

                var drawnPixel = target == 0
                    ? primary
                    : secondary;

                for (var mip = 0; mip < BlendProbeMipCount; mip++)
                {
                    var expected = mip == 0
                        ? [0, 0, 0, 255]
                        : drawnPixel;

                    var extent = BlendProbeTargetExtent >> mip;
                    var footprint = footprints[target * BlendProbeMipCount + mip];

                    VerifyDecorationBlendProbePixels(
                        mapped: (byte*)mapped,
                        footprint: footprint,
                        extent: extent,
                        expected: expected,
                        target: slot,
                        mip: mip);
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

    private static void VerifyDecorationBlendProbePixels(
        byte* mapped,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint,
        int extent,
        ReadOnlySpan<byte> expected,
        int target,
        int mip)
    {
        const int channelTolerance = 1;

        for (var row = 0; row < extent; row++)
        {
            var pixels = EntityMaskProbeReadbackRow(
                data: mapped,
                layout: footprint,
                row: row);

            for (var offset = 0; offset < extent * BlendProbeChannels; offset++)
            {
                if (Math.Abs(value: pixels[offset] - expected[index: offset % BlendProbeChannels]) > channelTolerance)
                {
                    throw new InvalidOperationException(
                        message:
                        $"Decoration blend probe pixel differs: target={target}, mip={mip}, row={row}, byte={offset}.");
                }
            }
        }
    }
}
