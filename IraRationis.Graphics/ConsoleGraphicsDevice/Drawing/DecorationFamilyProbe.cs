// /*
//  * @file DecorationFamilyProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\DecorationFamilyProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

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

    private const byte SparseFamilyProbeMask = 0x05;

    private static void VerifyDecorationFamilyGpu(
        nint queue)
    {
        VerifyDecorationFamilyGpu(
            queue: queue,
            saturationMultiplier: 1.0f,
            primaryColor: 0xFF0000FF,
            expectedGreenBlue: 0,
            trailingMask: false);

        VerifyDecorationFamilyGpu(
            queue: queue,
            saturationMultiplier: 0.5f,
            primaryColor: 0xFF0000FF,
            expectedGreenBlue: 188,
            trailingMask: false);

        VerifyDecorationFamilyGpu(
            queue: queue,
            saturationMultiplier: 1.5f,
            primaryColor: 0xFF8080FF,
            expectedGreenBlue: 137,
            trailingMask: false);

        VerifyDecorationFamilyGpu(
            queue: queue,
            saturationMultiplier: 1.0f,
            primaryColor: 0xFF0000FF,
            expectedGreenBlue: 0,
            trailingMask: true);

        VerifyDecorationFamilyGpu(
            queue: queue,
            saturationMultiplier: 1.0f,
            primaryColor: 0xFF0000FF,
            expectedGreenBlue: 0,
            trailingMask: true,
            outputMask: SparseFamilyProbeMask,
            sampledPrimary: true);
    }

    private static void VerifyDecorationFamilyGpu(
        nint queue,
        float saturationMultiplier,
        uint primaryColor,
        byte expectedGreenBlue,
        bool trailingMask,
        byte outputMask = FamilyProbeMask,
        bool sampledPrimary = false)
    {
        const D3D12_DESCRIPTOR_HEAP_TYPE rtvHeap = D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
        const uint readbackHeap = (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK;
        nint views = 0;
        nint samplers = 0;
        nint readback = 0;
        nint sample = 0;
        Span<nint> textures = stackalloc nint[FamilyProbeTargets];
        Span<ColorPassAttachment> attachments = stackalloc ColorPassAttachment[FamilyProbeTargets];
        var footprints = stackalloc D3D12_PLACED_SUBRESOURCE_FOOTPRINT[FamilyProbeTargets * BlendProbeMipCount];
        textures.Clear();

        try
        {
            views = CreateEntityMaskProbeHeap(
                type: rtvHeap,
                count: FamilyProbeTargets * BlendProbeMipCount + 1);

            if (sampledPrimary)
            {
                sample = CreateDecorationBlendProbeTexture(
                    extent: 1,
                    mips: 1,
                    format: BlendProbeLinearFormat);
            }

            using var utility = AcquireUtilityContext(
                uploadBytes: DecorationPackedChannelsCompiler.UploadBytes,
                descriptorCount: DecorationPackedChannelsCompiler.DescriptorCount);

            if (!CreateIndexedUiHeap(
                    kind: (uint)D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_SAMPLER,
                    count: DecorationPackedChannelsCompiler.DescriptorCount,
                    heap: out samplers))
            {
                throw new InvalidOperationException(message: "Decoration family probe sampler heap creation failed.");
            }

            MapPlanarColorUpload(
                host: utility.Upload,
                snapshot: PackDecorationFamilyProbeMaterial(
                    saturationMultiplier: saturationMultiplier,
                    primaryColor: primaryColor,
                    trailingMask: trailingMask,
                    outputMask: outputMask,
                    sampledPrimary: sampledPrimary));

            WriteDecorationFamilyProbeInputs(
                views: utility.Heap,
                samplers: samplers,
                sample: sample);

            var descriptor = ((ID3D12DescriptorHeap*)views)->GetCPUDescriptorHandleForHeapStart();
            var stride = _host->GetDescriptorHandleIncrementSize(DescriptorHeapType: rtvHeap);
            var sentinel = stackalloc float[] { 0, 0, 0, 1 };
            var bytes = 0UL;

            for (var slot = 0; slot < FamilyProbeTargets; slot++)
            {
                var format = slot == 0
                    ? BlendProbeSrgbFormat
                    : BlendProbeLinearFormat;

                var texture = CreateDecorationBlendProbeTexture(
                    extent: BlendProbeTargetExtent,
                    mips: BlendProbeMipCount,
                    format: format);

                textures[index: slot] = texture;

                WriteDecorationBlendProbeTarget(
                    resource: texture,
                    format: format,
                    mip: 0,
                    descriptor: descriptor);

                ClearDecorationBlendProbeTarget(
                    list: utility.List,
                    resource: texture,
                    descriptor: descriptor,
                    mip: 0,
                    color: sentinel,
                    after: ColorPassCommonState);

                descriptor.ptr += stride;

                WriteDecorationBlendProbeTarget(
                    resource: texture,
                    format: format,
                    mip: BlendProbeTargetMip,
                    descriptor: descriptor);

                if ((outputMask & (1 << slot)) == 0)
                {
                    ClearDecorationBlendProbeTarget(
                        list: utility.List,
                        resource: texture,
                        descriptor: descriptor,
                        mip: BlendProbeTargetMip,
                        color: sentinel,
                        after: ColorPassCommonState);
                }

                attachments[index: slot] = new ColorPassAttachment(
                    Resource: 0,
                    Host: texture,
                    Descriptor: descriptor.ptr,
                    Subresource: BlendProbeTargetMip,
                    CoversResource: false);

                descriptor.ptr += stride;

                bytes = PlanDecorationBlendProbeReadback(
                    resource: texture,
                    start: bytes,
                    footprints: footprints + slot * BlendProbeMipCount);
            }

            if (sampledPrimary)
            {
                var red = stackalloc float[] { 1, 0, 0, 1 };

                WriteDecorationBlendProbeTarget(
                    resource: sample,
                    format: BlendProbeLinearFormat,
                    mip: 0,
                    descriptor: descriptor);

                ClearDecorationBlendProbeTarget(
                    list: utility.List,
                    resource: sample,
                    descriptor: descriptor,
                    mip: 0,
                    color: red,
                    after: AtlasShaderRead);
            }

            var viewport = new D3D12_VIEWPORT
                { Width = BlendProbeDrawExtent, Height = BlendProbeDrawExtent, MaxDepth = 1 };

            var scissor = new RECT { right = BlendProbeDrawExtent, bottom = BlendProbeDrawExtent };

            RecordDecorationMaterialDraw(
                utility: utility,
                filters: (ID3D12DescriptorHeap*)samplers,
                attachments: attachments,
                viewport: viewport,
                scissor: scissor,
                pass: DecorationMaterialPass.MaterialFamily,
                familyMask: outputMask);

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: bytes),
                    heapKind: readbackHeap,
                    state: CopyDestination,
                    output: &readback),
                operation: "decoration family probe readback");

            RequireHostObject(
                value: readback,
                name: "decoration family probe readback");

            for (var slot = 0; slot < FamilyProbeTargets; slot++)
            {
                var texture = textures[index: slot];

                TransitionHostResource(
                    list: utility.List,
                    resource: texture,
                    before: ColorPassCommonState,
                    after: CopySource);

                for (var mip = 0; mip < BlendProbeMipCount; mip++)
                {
                    CopyEntityMaskProbePlane(
                        commands: (ID3D12GraphicsCommandList*)utility.List,
                        resource: texture,
                        plane: (uint)mip,
                        readback: readback,
                        footprint: footprints[slot * BlendProbeMipCount + mip]);
                }
            }

            utility.SubmitAndWait(queue: queue);

            VerifyDecorationFamilyProbeReadback(
                readback: readback,
                bytes: bytes,
                footprints: footprints,
                expectedGreenBlue: expectedGreenBlue,
                trailingMask: trailingMask,
                outputMask: outputMask,
                sampledPrimary: sampledPrimary);

            Console.WriteLine(
                value: $"[graphics-probe] Decoration material family color, normal, and channel mip readback passed; "
                + $"saturation={saturationMultiplier}; trailingMask={trailingMask}; "
                + $"outputMask=0x{outputMask:X}; sampledPrimary={sampledPrimary}.");
        }
        finally
        {
            ReleaseHostObject(value: readback);
            ReleaseHostObject(value: samplers);
            ReleaseHostObject(value: views);
            ReleaseHostObject(value: sample);

            foreach (var texture in textures)
            {
                ReleaseHostObject(value: texture);
            }
        }
    }

    private static byte[] PackDecorationFamilyProbeMaterial(
        float saturationMultiplier,
        uint primaryColor,
        bool trailingMask,
        byte outputMask,
        bool sampledPrimary)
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

        var material = new byte[DecorationAtlasCompiler.MaterialBytes
            * (trailingMask
                ? 2
                : 1)];

        var upload = new byte[DecorationPackedChannelsCompiler.UploadBytes];

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants,
            value: trailingMask
                ? 2U
                : 1U);

        var end = sampledPrimary && trailingMask
            ? 2U
            : 1U;

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants.AsSpan(start: rangeEnd),
            value: end);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: material.AsSpan(start: flags),
            value: constantColor | constantNormal | constantSecond | bypassProjection);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: material.AsSpan(start: packedColor),
            value: primaryColor);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: material.AsSpan(start: packedNormal),
            value: positiveZ);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: material.AsSpan(start: packedSecond),
            value: green);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: material.AsSpan(start: opacity),
            value: 1);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: material.AsSpan(start: saturation),
            value: saturationMultiplier);

        if (sampledPrimary)
        {
            const uint inactiveFlag = 0x00000200;

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: material.AsSpan(start: flags),
                value: constantNormal | constantSecond | bypassProjection | inactiveFlag);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: material,
                value: DecorationPackedChannelsCompiler.LayerDescriptorStart);
        }

        if (trailingMask)
        {
            // Null SRVs are deliberately installed by this probe; their alpha is zero.
            // An opaque, non-inverted mask must therefore suppress primary coverage.
            var mask = material.AsSpan(start: DecorationAtlasCompiler.MaterialBytes);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: mask[flags..],
                value: DecorationAtlasCompiler.FollowingMask | bypassProjection);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: mask,
                value: DecorationPackedChannelsCompiler.LayerDescriptorStart + 1);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: mask[opacity..],
                value: sampledPrimary
                    ? 0.5f
                    : 1.0f);
        }

        if (!DecorationPackedChannelsCompiler.TryPack(
                constants: constants,
                materials: material,
                upload: upload,
                writableOutputs: outputMask,
                begin: out var begin,
                end: out var actualEnd,
                readsBase: out var readsBase,
                reason: out var reason)
            || begin != 0
            || actualEnd != end
            || readsBase)
        {
            throw new InvalidOperationException(message: $"Decoration family probe material refused: {reason}.");
        }

        return upload;
    }

    private static void WriteDecorationFamilyProbeInputs(
        nint views,
        nint samplers,
        nint sample)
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

        for (var slot = 0; slot < DecorationPackedChannelsCompiler.DescriptorCount; slot++)
        {
            var input = slot == DecorationPackedChannelsCompiler.LayerDescriptorStart
                ? sample
                : 0;

            _host->CreateShaderResourceView(
                pResource: (ID3D12Resource*)input,
                pDesc: &description,
                DestDescriptor: texture);

            _host->CreateSampler(
                pDesc: &sampler,
                DestDescriptor: filter);

            texture.ptr += viewStride;
            filter.ptr += filterStride;
        }
    }

    private static void VerifyDecorationFamilyProbeReadback(
        nint readback,
        ulong bytes,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT* footprints,
        byte expectedGreenBlue,
        bool trailingMask,
        byte outputMask,
        bool sampledPrimary)
    {
        var resource = (ID3D12Resource*)readback;
        var range = new D3D12_RANGE { End = checked((nuint)bytes) };
        void* mapped = null;

        CheckHostResult(
            resultCode: resource->Map(
                Subresource: 0,
                pReadRange: &range,
                ppData: &mapped),
            operation: "decoration family probe map");

        try
        {
            if (mapped == null)
            {
                throw new InvalidOperationException(message: "Decoration family probe readback returned null.");
            }

            for (var slot = 0; slot < FamilyProbeTargets; slot++)
            {
                ReadOnlySpan<byte> expected = slot switch
                {
                    1 when (outputMask & 2) == 0 => [0, 0, 0, 255],
                    0 when sampledPrimary => [188, 0, 0, 128],
                    0 when trailingMask => [0, 0, 0, 0],
                    0 => [255, expectedGreenBlue, expectedGreenBlue, 255],
                    1 => [128, 128, 255, 255],
                    var _ => [0, 255, 0, 255]
                };

                VerifyDecorationBlendProbePixels(
                    mapped: (byte*)mapped,
                    footprint: footprints[slot * BlendProbeMipCount],
                    extent: BlendProbeTargetExtent,
                    expected: [0, 0, 0, 255],
                    target: slot,
                    mip: 0);

                VerifyDecorationBlendProbePixels(
                    mapped: (byte*)mapped,
                    footprint: footprints[slot * BlendProbeMipCount + BlendProbeTargetMip],
                    extent: BlendProbeDrawExtent,
                    expected: expected,
                    target: slot,
                    mip: BlendProbeTargetMip);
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
}
