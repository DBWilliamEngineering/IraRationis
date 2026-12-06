// /*
//  * @file IndexedUi.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\IndexedUi.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Drawing;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Raster;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int IndexedUiConstantAlignment = 256;

    private const int IndexedUiBatchSelectorOffset = 6;

    private const ulong IndexedUiTextureDescriptorBytes = 32;

    private const ulong IndexedUiPixelConstantTableOffset = 96;

    private const uint IndexedUiTriangleListTopology = 4;

    private const int TriangleIndexCount = 3;

    private const string IndexedUiVertexShaderProfile = "vs_5_1";

    private const string IndexedUiPixelShaderProfile = "ps_5_1";

    private const int MaximumRecordedIndexedUiPipelines = 64;

    private const int IndexedUiSkippedPreparation = DeferredDrawSkippedPreparation;

    private const int IndexedUiSkippedCompletion = DeferredDrawSkippedCompletion;

    private static readonly ConditionalWeakTable<RecordedCommandState, Dictionary<nint, IndexedUiPipeline>>
        IndexedUiRecordingPipelines = new();
    private static readonly NativePipelineCache<GraphicsPipelineMetadata, IndexedUiPipeline> SharedIndexedUiPipelines =
        new(
            name: "indexed-ui",
            handles: static pipeline => (pipeline.Root, pipeline.Pipeline));

    private static readonly object TextureAccessSupportGate = new();

    private static readonly Dictionary<uint, D3D12_FORMAT_SUPPORT1> TextureAccessSupport = new();

    private static nint _textureAccessSupportDevice;

    private static readonly bool EnableUnresolvedUiProducerProbe =
        Environment.GetEnvironmentVariable(variable: "IRX_PROBE_SKIP_UNRESOLVED_INDEXED_UI") == "1";

    private static long _unresolvedIndexedUiDraws;

    private static bool RejectIndexedUi(
        string reason)
    {
        Console.Error.WriteLine(value: $"[graphics] indexed-ui REFUSED: {reason}.");

        return false;
    }

    private static bool SupportsHostTextureSampling(
        uint format)
    {
        return SupportsHostTextureAccess(
            format: format,
            requiredSupport: D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_SAMPLE);
    }

    private static bool SupportsHostTextureAccess(
        uint format,
        D3D12_FORMAT_SUPPORT1 requiredSupport)
    {
        lock (TextureAccessSupportGate)
        {
            var device = (nint)_host;

            if (_textureAccessSupportDevice != device)
            {
                TextureAccessSupport.Clear();
                _textureAccessSupportDevice = device;
            }

            if (!TextureAccessSupport.TryGetValue(
                    key: format,
                    value: out var supported))
            {
                var support = new D3D12_FEATURE_DATA_FORMAT_SUPPORT { Format = (DXGI_FORMAT)format };

                var result = (int)_host->CheckFeatureSupport(
                    Feature: D3D12_FEATURE.D3D12_FEATURE_FORMAT_SUPPORT,
                    pFeatureSupportData: &support,
                    FeatureSupportDataSize: (uint)sizeof(D3D12_FEATURE_DATA_FORMAT_SUPPORT));

                supported = result >= 0
                    ? support.Support1
                    : 0;

                TextureAccessSupport[key: format] = supported;
            }

            return (supported & requiredSupport) == requiredSupport;
        }
    }

    private static bool TryGetUiArray(
        TextureSource source)
    {
        var d = ((ResourceObject*)source.Resource)->Description;
        var view = source.Description;

        if (d.Dimension != 3
            || d.Width < 64
            || d.Height < 64
            || d.SampleCount != 1
            || d.MipLevels == 0
            || d.DepthOrArraySize < 32
            || (d.Flags & 8U) != 0
            || !HostTextureViewFormats.TryGetColorCopyFormat(
                storage: d.Format,
                format: out var _))
        {
            return false;
        }

        return view is { Length: 40 }
            && ReadDescriptorUInt32(
                bytes: view,
                offset: 4)
            == 5
            && HostTextureViewFormats.IsSampledCompatible(
                guest: d,
                format: ReadDescriptorUInt32(
                    bytes: view,
                    offset: 0))
            && HostTextureViewFormats.IsComponentMapping(
                mapping: ReadDescriptorUInt32(
                    bytes: view,
                    offset: 8))
            && TextureUploadFormat(
                format: ReadDescriptorUInt32(
                    bytes: view,
                    offset: 0))
            && ReadDescriptorUInt32(
                bytes: view,
                offset: 16)
            == 0
            && (ReadDescriptorUInt32(
                    bytes: view,
                    offset: 20)
                == uint.MaxValue
                || (ReadDescriptorUInt32(
                        bytes: view,
                        offset: 20)
                    > 0
                    && ReadDescriptorUInt32(
                        bytes: view,
                        offset: 20)
                    <= d.MipLevels))
            && ReadDescriptorUInt32(
                bytes: view,
                offset: 24)
            <= d.DepthOrArraySize - 32
            && ReadDescriptorUInt32(
                bytes: view,
                offset: 28)
            >= 32
            && ReadDescriptorUInt32(
                bytes: view,
                offset: 28)
            <= d.DepthOrArraySize
            - ReadDescriptorUInt32(
                bytes: view,
                offset: 24)
            && ReadDescriptorUInt32(
                bytes: view,
                offset: 32)
            == 0;
    }

    // Extended console sampler ABI field locations cross-checked against the guest
    // caller and FiveStar's documented ConsoleSamplerDescription. Translate only
    // point/linear/anisotropic and native min/max reduction; reject comparison sampling here.
    private static bool TryTranslateUiSampler(
        DescriptorMetadata record,
        out D3D12_SAMPLER_DESC sampler)
    {
        sampler = default(D3D12_SAMPLER_DESC);

        if (record.Description is not { } bytes)
        {
            return false;
        }

        if (record.Kind == 22 && bytes.Length == 52 && sizeof(D3D12_SAMPLER_DESC) == 52)
        {
            sampler = MemoryMarshal.Read<D3D12_SAMPLER_DESC>(source: bytes);
            var filter = (uint)sampler.Filter;
            var basic = filter & ~0x180U;

            return (filter & 0x180U) != 0x80U
                && basic is 0 or 1 or 4 or 5 or 16 or 17 or 20 or 21 or 0x55
                && (uint)sampler.AddressU is >= 1 and <= 5
                && (uint)sampler.AddressV is >= 1 and <= 5
                && (uint)sampler.AddressW is >= 1 and <= 5
                && sampler.MaxAnisotropy <= 16
                && float.IsFinite(f: sampler.MipLODBias)
                && float.IsFinite(f: sampler.MinLOD)
                && float.IsFinite(f: sampler.MaxLOD)
                && sampler.MinLOD <= sampler.MaxLOD;
        }

        if (record.Kind != 61 || bytes.Length != 108 || sizeof(D3D12_SAMPLER_DESC) != 52)
        {
            return false;
        }

        var mag = ReadDescriptorUInt32(
            bytes: bytes,
            offset: 4);

        var min = ReadDescriptorUInt32(
            bytes: bytes,
            offset: 8);

        var mip = ReadDescriptorUInt32(
            bytes: bytes,
            offset: 12);

        var comparison = ReadDescriptorUInt32(
            bytes: bytes,
            offset: 64);

        var reduction = ReadDescriptorUInt32(
            bytes: bytes,
            offset: 20);

        var u = ReadDescriptorUInt32(
            bytes: bytes,
            offset: 24);

        var v = ReadDescriptorUInt32(
            bytes: bytes,
            offset: 28);

        var w = ReadDescriptorUInt32(
            bytes: bytes,
            offset: 32);

        if (mag is < 1 or > 3
            || min is < 1 or > 3
            || mip is < 1 or > 2
            || comparison is not (0 or 1)
            || reduction > 2
            || u is < 1 or > 5
            || v is < 1 or > 5
            || w is < 1 or > 5)
        {
            return false;
        }

        Span<uint> words = stackalloc uint[13];
        words.Clear();

        words[index: 0] = mag == 3 || min == 3
            ? 0x55U
            : ((min - 1) << 4) | ((mag - 1) << 2) | (mip - 1);

        words[index: 0] |= reduction switch { 1 => 0x100U, 2 => 0x180U, var _ => 0U };
        words[index: 1] = u;
        words[index: 2] = v;
        words[index: 3] = w;

        words[index: 4] = ReadDescriptorUInt32(
            bytes: bytes,
            offset: 48);

        words[index: 5] = Math.Clamp(
            value: ReadDescriptorUInt32(
                bytes: bytes,
                offset: 52),
            min: 1U,
            max: 16U);

        words[index: 6] = 1;

        for (var i = 0; i < 4; i++)
        {
            words[index: 7 + i] = ReadDescriptorUInt32(
                bytes: bytes,
                offset: 68 + i * 4);
        }

        words[index: 11] = ReadDescriptorUInt32(
            bytes: bytes,
            offset: 36);

        words[index: 12] = ReadDescriptorUInt32(
            bytes: bytes,
            offset: 40);

        sampler = MemoryMarshal.Read<D3D12_SAMPLER_DESC>(source: MemoryMarshal.AsBytes(span: words));

        return float.IsFinite(f: sampler.MipLODBias)
            && sampler.MipLODBias is >= -16 and <= 15.99f
            && float.IsFinite(f: sampler.MinLOD)
            && float.IsFinite(f: sampler.MaxLOD)
            && sampler.MinLOD <= sampler.MaxLOD;
    }

    private static void VerifyIndexedUiSampler()
    {
        var bytes = new byte[108];
        var words = MemoryMarshal.Cast<byte, uint>(span: bytes);
        words[index: 1] = 2;
        words[index: 2] = 1;
        words[index: 3] = 2;
        words[index: 6] = 1;
        words[index: 7] = 3;
        words[index: 8] = 3;
        words[index: 10] = BitConverter.SingleToUInt32Bits(value: 12.0f);
        words[index: 13] = 1;
        words[index: 16] = 1;

        var record = new DescriptorMetadata(
            Kind: 61,
            Resource: 0,
            ResourceGeneration: 0,
            Counter: 0,
            CounterGeneration: 0,
            Description: bytes,
            Extra: null);

        if (!TryTranslateUiSampler(
                record: record,
                sampler: out var sampler)
            || (uint)sampler.Filter != 5
            || (uint)sampler.AddressU != 1
            || (uint)sampler.AddressV != 3
            || sampler.MaxLOD != 12.0f)
        {
            throw new InvalidOperationException(message: "Indexed UI ordinary sampler translation failed.");
        }

        words[index: 5] = 1;

        if (!TryTranslateUiSampler(
                record: record,
                sampler: out sampler)
            || (uint)sampler.Filter != 0x105U)
        {
            throw new InvalidOperationException(message: "Indexed UI minimum reduction sampler rejected.");
        }

        words[index: 5] = 2;

        if (!TryTranslateUiSampler(
                record: record,
                sampler: out sampler)
            || (uint)sampler.Filter != 0x185U)
        {
            throw new InvalidOperationException(message: "Indexed UI maximum reduction sampler rejected.");
        }

        words[index: 5] = 3;

        if (TryTranslateUiSampler(
                record: record,
                sampler: out var _))
        {
            throw new InvalidOperationException(message: "Indexed UI unsupported reduction sampler accepted.");
        }

        VertexInputElement[] alphaLayout =
        [
            new(
                Name: "COLOR",
                Index: 0,
                Format: 28,
                Slot: 0,
                Offset: 0,
                Class: 0,
                Step: 0),
            new(
                Name: "TEXCOORD",
                Index: 0,
                Format: 16,
                Slot: 0,
                Offset: 4,
                Class: 0,
                Step: 0),
            new(
                Name: "POSITION",
                Index: 0,
                Format: 16,
                Slot: 0,
                Offset: 12,
                Class: 0,
                Step: 0)
        ];

        if (!IsIndexedUiLayout(
                elements: alphaLayout,
                variant: IndexedUiVariant.AlphaMask)
            || IsIndexedUiLayout(
                elements: alphaLayout,
                variant: IndexedUiVariant.Plain)
            || IndexedUiCompiler.VertexStride(variant: IndexedUiVariant.AlphaMask) != 20
            || IndexedUiCompiler.VertexConstantBytes(variant: IndexedUiVariant.AlphaMask) != 64)
        {
            throw new InvalidOperationException(message: "Indexed UI alpha-mask layout contract failed.");
        }

        alphaLayout[2] = new VertexInputElement(
            Name: "POSITION",
            Index: 0,
            Format: 16,
            Slot: 0,
            Offset: 4,
            Class: 0,
            Step: 0);

        if (IsIndexedUiLayout(
                elements: alphaLayout,
                variant: IndexedUiVariant.AlphaMask))
        {
            throw new InvalidOperationException(message: "Indexed UI invalid position offset accepted.");
        }

        Console.WriteLine(
            value: "[graphics-probe] Indexed UI alpha-mask layout and sampler translation passed (CPU only).");
    }

    private static void VerifyIndexedUiDualAlpha()
    {
        VertexInputElement[] layout =
        [
            new(
                Name: "COLOR",
                Index: 0,
                Format: 28,
                Slot: 0,
                Offset: 0,
                Class: 0,
                Step: 0),
            new(
                Name: "TEXCOORD",
                Index: 0,
                Format: 16,
                Slot: 0,
                Offset: 4,
                Class: 0,
                Step: 0),
            new(
                Name: "POSITION",
                Index: 0,
                Format: 16,
                Slot: 0,
                Offset: 12,
                Class: 0,
                Step: 0)
        ];

        const IndexedUiVariant dualAlpha = IndexedUiVariant.DualAlphaMask;

        if (!IndexedUiCompiler.TryClassify(
                vertex: IndexedUiCompiler.DualAlphaVertexHash,
                pixel: IndexedUiCompiler.DualAlphaPixelHash,
                variant: out var variant)
            || variant != dualAlpha
            || IndexedUiCompiler.TryClassify(
                vertex: IndexedUiCompiler.DualAlphaVertexHash,
                pixel: IndexedUiCompiler.AlphaPixelHash,
                variant: out var _)
            || IndexedUiCompiler.TryClassify(
                vertex: IndexedUiCompiler.AlphaVertexHash,
                pixel: IndexedUiCompiler.DualAlphaPixelHash,
                variant: out var _)
            || IndexedUiCompiler.VertexStride(variant: dualAlpha) != 20
            || IndexedUiCompiler.VertexConstantBytes(variant: dualAlpha) != 96
            || IndexedUiVertexConstantsOffset(variant: dualAlpha) != 64
            || !IsIndexedUiLayout(
                elements: layout,
                variant: dualAlpha))
        {
            throw new InvalidOperationException(
                message: "Indexed UI dual alpha mask input or binding contract failed.");
        }

        layout[1] = new VertexInputElement(
            Name: "TEXCOORD",
            Index: 0,
            Format: 16,
            Slot: 0,
            Offset: 8,
            Class: 0,
            Step: 0);

        if (IsIndexedUiLayout(
                elements: layout,
                variant: dualAlpha))
        {
            throw new InvalidOperationException(
                message: "Indexed UI dual alpha mask accepted an invalid texture coordinate offset.");
        }

        if (CompileHostShader(
                source: IndexedUiCompiler.DualAlphaVertexSource,
                profile: IndexedUiVertexShaderProfile,
                report: Console.Out)
            == null
            || CompileHostShader(
                source: IndexedUiCompiler.DualAlphaPixelSource,
                profile: IndexedUiPixelShaderProfile,
                report: Console.Out)
            == null
            || SerializeIndexedUiRoot() == null)
        {
            throw new InvalidOperationException(
                message: "Indexed UI dual alpha mask host shader compilation or root serialization failed.");
        }

        Console.WriteLine(
            value:
            "[graphics-probe] Indexed UI dual alpha mask layout, bindings, host shaders and root serialization passed (no GPU draw).");
    }

    private static void VerifyIndexedUiBatchedMask()
    {
        const IndexedUiVariant batchedMask = IndexedUiVariant.BatchedMask;

        VertexInputElement[] layout =
        [
            new(
                Name: "COLOR",
                Index: 0,
                Format: 28,
                Slot: 0,
                Offset: 0,
                Class: 0,
                Step: 0),
            new(
                Name: "COLOR",
                Index: 1,
                Format: 28,
                Slot: 0,
                Offset: 4,
                Class: 0,
                Step: 0),
            new(
                Name: "POSITION",
                Index: 0,
                Format: 16,
                Slot: 0,
                Offset: 8,
                Class: 0,
                Step: 0)
        ];

        if (!IndexedUiCompiler.TryClassify(
                vertex: IndexedUiCompiler.BatchedMaskVertexHash,
                pixel: IndexedUiCompiler.BatchedMaskPixelHash,
                variant: out var variant)
            || variant != batchedMask
            || IndexedUiCompiler.TryClassify(
                vertex: IndexedUiCompiler.BatchedMaskVertexHash,
                pixel: IndexedUiCompiler.AlphaPixelHash,
                variant: out var _)
            || IndexedUiCompiler.VertexStride(variant: batchedMask) != 16
            || !IsIndexedUiLayout(
                elements: layout,
                variant: batchedMask)
            || IndexedUiVertexConstantsOffset(variant: batchedMask) != 32
            || IndexedUiVertexConstantBytes(
                variant: batchedMask,
                descriptorSize: 2304)
            != 2304
            || IndexedUiVertexConstantBytes(
                variant: batchedMask,
                descriptorSize: 256)
            != 192
            || IndexedUiVertexConstantBytes(
                variant: batchedMask,
                descriptorSize: 65536)
            != 24576)
        {
            throw new InvalidOperationException(message: "Indexed UI batched mask layout or binding contract failed.");
        }

        VerifyIndexedUiBatchSelectors(
            variant: batchedMask,
            selectorScale: 1530.06f);

        if (CompileHostShader(
                source: IndexedUiCompiler.BatchedMaskVertexSource,
                profile: IndexedUiVertexShaderProfile,
                report: Console.Out)
            == null
            || CompileHostShader(
                source: IndexedUiCompiler.BatchedMaskPixelSource,
                profile: IndexedUiPixelShaderProfile,
                report: Console.Out)
            == null
            || SerializeIndexedUiRoot(twoTextures: false) == null)
        {
            throw new InvalidOperationException(
                message: "Indexed UI batched mask host shader compilation or root serialization failed.");
        }

        Console.WriteLine(
            value:
            "[graphics-probe] Indexed UI batched mask layout, bindings, selectors, host shaders and root serialization passed (no GPU draw).");
    }

    private static void VerifyIndexedUiBatchedDualTexture()
    {
        const IndexedUiVariant expectedVariant = IndexedUiVariant.BatchedDualTexture;

        VertexInputElement[] layout =
        [
            new(
                Name: "COLOR",
                Index: 0,
                Format: 28,
                Slot: 0,
                Offset: 0,
                Class: 0,
                Step: 0),
            new(
                Name: "COLOR",
                Index: 1,
                Format: 28,
                Slot: 0,
                Offset: 4,
                Class: 0,
                Step: 0),
            new(
                Name: "POSITION",
                Index: 0,
                Format: 16,
                Slot: 0,
                Offset: 8,
                Class: 0,
                Step: 0)
        ];

        if (!IndexedUiCompiler.TryClassify(
                vertex: IndexedUiCompiler.BatchedDualTextureVertexHash,
                pixel: IndexedUiCompiler.BatchedDualTexturePixelHash,
                variant: out var variant)
            || variant != expectedVariant
            || IndexedUiCompiler.TryClassify(
                vertex: IndexedUiCompiler.BatchedDualTextureVertexHash,
                pixel: IndexedUiCompiler.BatchedMaskPixelHash,
                variant: out var _)
            || IndexedUiCompiler.VertexStride(variant: variant) != 16
            || !IsIndexedUiLayout(
                elements: layout,
                variant: variant)
            || IndexedUiCompiler.TextureCount(variant: variant) != 2
            || IndexedUiVertexConstantsOffset(variant: variant) != 64
            || IndexedUiCompiler.VertexConstantBytes(variant: variant) != 64
            || IndexedUiCompiler.PixelConstantBytes(variant: variant) != 32
            || IndexedUiVertexConstantBytes(
                variant: variant,
                descriptorSize: 1536)
            != 1536
            || IndexedUiVertexConstantBytes(
                variant: variant,
                descriptorSize: 1535)
            != 1472
            || IndexedUiVertexConstantBytes(
                variant: variant,
                descriptorSize: 65536)
            != 16384
            || IndexedUiUsesSampler(variant: variant))
        {
            throw new InvalidOperationException(
                message: "Indexed UI batched dual texture layout or binding contract failed.");
        }

        VerifyIndexedUiBatchSelectors(
            variant: variant,
            selectorScale: 1020.04f);

        if (CompileHostShader(
                source: IndexedUiCompiler.BatchedDualTextureVertexSource,
                profile: IndexedUiVertexShaderProfile,
                report: Console.Out)
            == null
            || CompileHostShader(
                source: IndexedUiCompiler.BatchedDualTexturePixelSource,
                profile: IndexedUiPixelShaderProfile,
                report: Console.Out)
            == null
            || SerializeIndexedUiRoot(
                twoTextures: true,
                usesSampler: false)
            == null)
        {
            throw new InvalidOperationException(
                message: "Indexed UI batched dual texture shader compilation or root serialization failed.");
        }

        Console.WriteLine(
            value:
            "[graphics-probe] Indexed UI batched dual texture layout, bindings, selectors, host shaders and root serialization passed (no GPU draw).");
    }

    private static void VerifyIndexedUiBatchSelectors(
        IndexedUiVariant variant,
        float selectorScale)
    {
        const int vectorBytes = 4 * sizeof(float);
        var batchBytes = IndexedUiCompiler.BatchConstantBytes(variant: variant);
        var rowsPerBatch = batchBytes / vectorBytes;

        for (var batchIndex = 0; batchIndex < IndexedUiCompiler.BatchedMaskMaximumBatches; batchIndex++)
        {
            for (var row = 0; row < rowsPerBatch; row++)
            {
                var shaderIndex = (int)MathF.FusedMultiplyAdd(
                    x: batchIndex / 255f,
                    y: selectorScale,
                    z: row + 0.1f);

                if (shaderIndex != batchIndex * rowsPerBatch + row)
                {
                    throw new InvalidOperationException(
                        message: $"Indexed UI {variant} UNORM selector conversion differs.");
                }
            }
        }

        const int stride = 16;
        const int largestReferencedSelector = 23;
        var constantBytes = (largestReferencedSelector + 1) * batchBytes;

        var plan = new IndexedUploadPlan(
            IndexAddress: 0x2000,
            IndexFormat: 57,
            VertexBytes: 5 * stride,
            VertexStride: stride,
            IndexOffset: 0,
            IndexBytes: 6,
            Capacity: 6,
            BaseVertex: -3);

        var vertices = new byte[3 * stride];
        vertices[IndexedUiBatchSelectorOffset] = 1;
        vertices[stride + IndexedUiBatchSelectorOffset] = byte.MaxValue;
        vertices[2 * stride + IndexedUiBatchSelectorOffset] = largestReferencedSelector;

        if (!AreIndexedUiBatchesPresent(
                plan: plan,
                indices: [4, 0, 6, 0, 4, 0],
                referencedVertices: vertices,
                firstVertexByte: stride,
                constantBytes: constantBytes,
                batchBytes: batchBytes)
            || !AreIndexedUiBatchesPresent(
                plan: plan with { IndexFormat = 42, IndexBytes = 12 },
                indices: [4, 0, 0, 0, 6, 0, 0, 0, 4, 0, 0, 0],
                referencedVertices: vertices,
                firstVertexByte: stride,
                constantBytes: constantBytes,
                batchBytes: batchBytes)
            || AreIndexedUiBatchesPresent(
                plan: plan,
                indices: [4, 0, 5, 0, 6, 0],
                referencedVertices: vertices,
                firstVertexByte: stride,
                constantBytes: constantBytes,
                batchBytes: batchBytes)
            || AreIndexedUiBatchesPresent(
                plan: plan,
                indices: [4, 0, 6, 0, 4, 0],
                referencedVertices: vertices,
                firstVertexByte: stride,
                constantBytes: constantBytes - batchBytes,
                batchBytes: batchBytes))
        {
            throw new InvalidOperationException(
                message: $"Indexed UI {variant} selected constants outside the referenced range.");
        }
    }

    private static bool TryResolveUiSampler(
        RecordedCommandState state,
        out D3D12_SAMPLER_DESC sampler,
        out ulong handle,
        out DescriptorToken token)
    {
        sampler = default(D3D12_SAMPLER_DESC);
        handle = 0;
        token = default(DescriptorToken);

        const uint samplerRootSlot = 1;

        if (!state.Graphics.TryGetFirstConstant(
                slot: samplerRootSlot,
                value: out var samplerIndex))
        {
            return false;
        }

        if (!TryReadNativeSampler(
                heaps: state.Heaps,
                index: samplerIndex,
                sampler: out sampler,
                handle: out handle,
                token: out token))
        {
            Console.Error.WriteLine(
                value:
                $"[graphics] indexed-ui sampler rejected: index={samplerIndex}; native heap or descriptor contract.");

            return false;
        }

        return true;
    }

    private static byte[]? SerializeIndexedUiRoot(
        bool twoTextures = true,
        bool usesSampler = true)
    {
        var parameters = stackalloc D3D12_ROOT_PARAMETER1[4];
        var ranges = stackalloc D3D12_DESCRIPTOR_RANGE1[2];

        for (var i = 0; i < 2; i++)
        {
            parameters[i] = new D3D12_ROOT_PARAMETER1 { ParameterType = (D3D12_ROOT_PARAMETER_TYPE)2 };
            parameters[i].Anonymous.Descriptor = new D3D12_ROOT_DESCRIPTOR1 { ShaderRegister = (uint)i };

            ranges[i] = new D3D12_DESCRIPTOR_RANGE1
            {
                RangeType = (D3D12_DESCRIPTOR_RANGE_TYPE)(i == 0
                    ? 0
                    : 3),
                NumDescriptors = (uint)(i == 0 && twoTextures
                    ? 2
                    : 1)
            };

            parameters[i + 2] = new D3D12_ROOT_PARAMETER1
                { ParameterType = 0, ShaderVisibility = (D3D12_SHADER_VISIBILITY)5 };

            parameters[i + 2].Anonymous.DescriptorTable = new D3D12_ROOT_DESCRIPTOR_TABLE1
                { NumDescriptorRanges = 1, pDescriptorRanges = ranges + i };
        }

        var desc = new D3D12_VERSIONED_ROOT_SIGNATURE_DESC { Version = (D3D_ROOT_SIGNATURE_VERSION)2 };

        desc.Anonymous.Desc_1_1 = new D3D12_ROOT_SIGNATURE_DESC1
        {
            NumParameters = usesSampler
                ? 4U
                : 3U,
            pParameters = parameters, Flags = (D3D12_ROOT_SIGNATURE_FLAGS)1
        };

        var blob = (nint)0;
        var errors = (nint)0;

        try
        {
            var hr = SerializeWorkbenchRoot(
                description: &desc,
                blob: &blob,
                errors: &errors);

            if (errors != 0)
            {
                Console.Error.WriteLine(
                    value: Encoding
                        .UTF8.GetString(
                            bytes: ReadShaderBlob(
                                blob: errors,
                                limit: 1024 * 1024))
                        .TrimEnd(trimChar: '\0'));
            }

            return hr >= 0 && blob != 0
                ? ReadShaderBlob(
                    blob: blob,
                    limit: 1024 * 1024)
                : null;
        }
        finally
        {
            if (blob != 0)
            {
                _ = HostRelease(value: blob);
            }

            if (errors != 0)
            {
                _ = HostRelease(value: errors);
            }
        }
    }

    private static bool IsIndexedUiLayout(
        VertexInputElement[]? elements,
        IndexedUiVariant variant)
    {
        if (IndexedUiCompiler.BatchConstantBytes(variant: variant) != 0)
        {
            return elements is { Length: 3 }
                && elements[0]
                == new VertexInputElement(
                    Name: "COLOR",
                    Index: 0,
                    Format: 28,
                    Slot: 0,
                    Offset: 0,
                    Class: 0,
                    Step: 0)
                && elements[1]
                == new VertexInputElement(
                    Name: "COLOR",
                    Index: 1,
                    Format: 28,
                    Slot: 0,
                    Offset: 4,
                    Class: 0,
                    Step: 0)
                && elements[2]
                == new VertexInputElement(
                    Name: "POSITION",
                    Index: 0,
                    Format: 16,
                    Slot: 0,
                    Offset: 8,
                    Class: 0,
                    Step: 0);
        }

        var hasTextureCoordinate = variant is IndexedUiVariant.AlphaMask or IndexedUiVariant.DualAlphaMask;

        if (elements == null
            || elements.Length
            != (hasTextureCoordinate
                ? 3
                : 2)
            || elements[0]
            != new VertexInputElement(
                Name: "COLOR",
                Index: 0,
                Format: 28,
                Slot: 0,
                Offset: 0,
                Class: 0,
                Step: 0))
        {
            return false;
        }

        return hasTextureCoordinate
            ? elements[1]
            == new VertexInputElement(
                Name: "TEXCOORD",
                Index: 0,
                Format: 16,
                Slot: 0,
                Offset: 4,
                Class: 0,
                Step: 0)
            && elements[2]
            == new VertexInputElement(
                Name: "POSITION",
                Index: 0,
                Format: 16,
                Slot: 0,
                Offset: 12,
                Class: 0,
                Step: 0)
            : elements[1]
            == new VertexInputElement(
                Name: "POSITION",
                Index: 0,
                Format: 16,
                Slot: 0,
                Offset: 4,
                Class: 0,
                Step: 0);
    }

    private static void VerifyIndexedUiTransformedTexture()
    {
        const IndexedUiVariant expectedVariant = IndexedUiVariant.TransformedTexture;

        VertexInputElement[] layout =
        [
            new(
                Name: "COLOR",
                Index: 0,
                Format: 28,
                Slot: 0,
                Offset: 0,
                Class: 0,
                Step: 0),
            new(
                Name: "POSITION",
                Index: 0,
                Format: 16,
                Slot: 0,
                Offset: 4,
                Class: 0,
                Step: 0)
        ];

        if (!IndexedUiCompiler.TryClassify(
                vertex: IndexedUiCompiler.TransformedTextureVertexHash,
                pixel: IndexedUiCompiler.TransformedTexturePixelHash,
                variant: out var variant)
            || variant != expectedVariant
            || IndexedUiCompiler.TryClassify(
                vertex: IndexedUiCompiler.TransformedTextureVertexHash,
                pixel: IndexedUiCompiler.PlainPixelHash,
                variant: out var _)
            || IndexedUiCompiler.VertexStride(variant: variant) != 12
            || IndexedUiCompiler.VertexConstantBytes(variant: variant) != 64
            || IndexedUiCompiler.TextureCount(variant: variant) != 1
            || IndexedUiVertexConstantsOffset(variant: variant) != 32
            || !IsIndexedUiLayout(
                elements: layout,
                variant: variant))
        {
            throw new InvalidOperationException(
                message: "Transformed indexed UI shader binding or input layout differs.");
        }

        if (CompileHostShader(
                source: IndexedUiCompiler.TransformedTextureVertexSource,
                profile: IndexedUiVertexShaderProfile,
                report: Console.Out)
            == null
            || CompileHostShader(
                source: IndexedUiCompiler.TransformedTexturePixelSource,
                profile: IndexedUiPixelShaderProfile,
                report: Console.Out)
            == null
            || SerializeIndexedUiRoot(twoTextures: false) == null)
        {
            throw new InvalidOperationException(
                message: "Transformed indexed UI shaders or root were rejected by the host compiler.");
        }

        Console.WriteLine(
            value:
            "[graphics-probe] Transformed indexed UI layout, bindings, host shaders and root serialization passed (no GPU draw).");
    }

    private static ulong IndexedUiVertexConstantsOffset(
        IndexedUiVariant variant)
    {
        return (ulong)IndexedUiCompiler.TextureCount(variant: variant) * IndexedUiTextureDescriptorBytes;
    }

    private static bool IndexedUiUsesSampler(
        IndexedUiVariant variant)
    {
        return variant != IndexedUiVariant.BatchedDualTexture;
    }

    private static int IndexedUiVertexConstantBytes(
        IndexedUiVariant variant,
        uint descriptorSize)
    {
        var batchBytes = IndexedUiCompiler.BatchConstantBytes(variant: variant);

        if (batchBytes == 0)
        {
            return IndexedUiCompiler.VertexConstantBytes(variant: variant);
        }

        var batches = Math.Min(
            val1: descriptorSize / (uint)batchBytes,
            val2: IndexedUiCompiler.BatchedMaskMaximumBatches);

        return (int)batches * batchBytes;
    }

    private static bool AreIndexedUiBatchesPresent(
        IndexedUploadPlan plan,
        ReadOnlySpan<byte> indices,
        ReadOnlySpan<byte> referencedVertices,
        int firstVertexByte,
        int constantBytes,
        int batchBytes)
    {
        var batchCount = constantBytes / batchBytes;

        if (batchCount >= IndexedUiCompiler.BatchedMaskMaximumBatches)
        {
            return true;
        }

        var indexSize = plan.IndexFormat == 57
            ? sizeof(ushort)
            : sizeof(uint);

        for (var indexOffset = 0; indexOffset < indices.Length; indexOffset += indexSize)
        {
            var index = indexSize == sizeof(ushort)
                ? BinaryPrimitives.ReadUInt16LittleEndian(source: indices[indexOffset..])
                : BinaryPrimitives.ReadUInt32LittleEndian(source: indices[indexOffset..]);

            var vertexByte = (index + plan.BaseVertex) * plan.VertexStride - firstVertexByte;
            var selector = vertexByte + IndexedUiBatchSelectorOffset;

            if (selector < 0
                || selector >= referencedVertices.Length
                || referencedVertices[index: (int)selector] >= batchCount)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryPrepareIndexedUiHostState(
        GraphicsPipelineMetadata metadata,
        IndexedUiVariant variant,
        out GraphicsPipelineMetadata normalized,
        out uint colorFormat)
    {
        colorFormat = 0;

        if (!TextureStripDepthPolicy.TryNormalize(
                metadata: metadata,
                normalized: out normalized)
            || metadata.State.FirstOrDefault(predicate: static record => record.Kind == 15) is not
                { Bytes.Length: 40 } targets)
        {
            return false;
        }

        colorFormat = BinaryPrimitives.ReadUInt32LittleEndian(source: targets.Bytes.AsSpan(start: 4));

        if (colorFormat == HostTextureViewFormats.A8Unorm
            && (variant != IndexedUiVariant.Dithered
                || !ReferenceEquals(
                    objA: normalized,
                    objB: metadata)))
        {
            return false;
        }

        return IsPipelineStateCompatible(
            record: targets,
            rectangle: false,
            allowDepthless: true,
            colorFormat: colorFormat);
    }

    private static IndexedUiPipeline? GetIndexedUiPipeline(
        RecordedCommandState state,
        GraphicsPipelineMetadata metadata,
        IndexedUiVariant variant)
    {
        if (metadata.Root != state.Graphics.Signature || !IsRootSignature(value: metadata.Root))
        {
            return null;
        }

        var cache = IndexedUiRecordingPipelines.GetOrCreateValue(key: state);

        if (cache.TryGetValue(
                key: state.Pipeline,
                value: out var cached))
        {
            return cached;
        }

        var canCache = cache.Count < MaximumRecordedIndexedUiPipelines;

        if (SharedIndexedUiPipelines.Acquire(
                metadata: metadata,
                state: state) is { } shared)
        {
            if (canCache)
            {
                cache.Add(
                    key: state.Pipeline,
                    value: shared);
            }

            return shared;
        }

        if (Convert.ToHexString(inArray: SHA256.HashData(source: RootSignatureBlob(value: metadata.Root)))
            != IndexedUiCompiler.RootHash
            || !TryPrepareIndexedUiHostState(
                metadata: metadata,
                variant: variant,
                normalized: out var normalized,
                colorFormat: out var colorFormat)
            || metadata.InputLayout is not { } elements
            || !IsIndexedUiLayout(
                elements: elements,
                variant: variant))
        {
            return null;
        }

        var vertexSource = variant switch
        {
            IndexedUiVariant.AlphaMask => IndexedUiCompiler.AlphaVertexSource,
            IndexedUiVariant.DualAlphaMask => IndexedUiCompiler.DualAlphaVertexSource,
            IndexedUiVariant.BatchedMask => IndexedUiCompiler.BatchedMaskVertexSource,
            IndexedUiVariant.BatchedDualTexture => IndexedUiCompiler.BatchedDualTextureVertexSource,
            IndexedUiVariant.TransformedTexture => IndexedUiCompiler.TransformedTextureVertexSource,
            var _ => IndexedUiCompiler.VertexSource
        };

        var pixelSource = variant switch
        {
            IndexedUiVariant.Dithered => IndexedUiCompiler.PixelSource,
            IndexedUiVariant.Plain => IndexedUiCompiler.PlainPixelSource,
            IndexedUiVariant.AlphaMask => IndexedUiCompiler.AlphaPixelSource,
            IndexedUiVariant.DualAlphaMask => IndexedUiCompiler.DualAlphaPixelSource,
            IndexedUiVariant.BatchedMask => IndexedUiCompiler.BatchedMaskPixelSource,
            IndexedUiVariant.BatchedDualTexture => IndexedUiCompiler.BatchedDualTexturePixelSource,
            IndexedUiVariant.TransformedTexture => IndexedUiCompiler.TransformedTexturePixelSource,
            var _ => throw new ArgumentOutOfRangeException(paramName: nameof(variant))
        };

        var vs = CompileHostShader(
            source: vertexSource,
            profile: IndexedUiVertexShaderProfile,
            report: Console.Error);

        var ps = CompileHostShader(
            source: pixelSource,
            profile: IndexedUiPixelShaderProfile,
            report: Console.Error);

        var blob = SerializeIndexedUiRoot(
            twoTextures: IndexedUiCompiler.TextureCount(variant: variant) == 2,
            usesSampler: IndexedUiUsesSampler(variant: variant));

        if (vs == null || ps == null || blob == null)
        {
            return null;
        }

        var root = (void*)null;
        var native = (nint)0;

        try
        {
            var iid = RootSignatureId;

            fixed (byte* pointer = blob)
            {
                if (CreateWorkbenchRootSignature(
                        nodes: 0,
                        data: pointer,
                        size: (nuint)blob.Length,
                        iid: &iid,
                        root: &root)
                    < 0
                    || root == null)
                {
                    return null;
                }
            }

            native = CreatePlanarColorPipeline(
                root: root,
                vertexShader: vs,
                pixelShader: ps,
                metadata: normalized,
                elements: elements,
                report: Console.Error,
                colorFormat: colorFormat);

            if (native == 0)
            {
                return null;
            }

            var result = new IndexedUiPipeline(
                Root: (nint)root,
                Pipeline: native,
                ColorFormat: colorFormat);

            _ = state.HostViews.EnsureCapacity(capacity: state.HostViews.Count + 2);
            state.HostViews.Add(item: (nint)root);
            state.HostViews.Add(item: native);
            root = null;
            native = 0;

            if (canCache)
            {
                cache.Add(
                    key: state.Pipeline,
                    value: result);
            }

            SharedIndexedUiPipelines.Publish(
                metadata: metadata,
                value: result);

            return result;
        }
        finally
        {
            if (native != 0)
            {
                _ = HostRelease(value: native);
            }

            if (root != null)
            {
                _ = HostRelease(value: (nint)root);
            }
        }
    }

    private static bool TryRecordIndexedUi(
        nint self,
        uint indices,
        uint instances,
        uint first,
        int baseVertex,
        uint firstInstance)
    {
        var state = StateFor(self: self);
        GraphicsPipelineMetadata? metadata;

        lock (PipelineGate)
        {
            _ = GraphicsPipelines.TryGetValue(
                key: state.Pipeline,
                value: out metadata);
        }

        if (metadata == null || metadata.Shaders.Count != 2)
        {
            return false;
        }

        var vertexShader = metadata.Shaders[index: 0];
        var pixelShader = metadata.Shaders[index: 1];

        if (vertexShader.Stage == 2)
        {
            (vertexShader, pixelShader) = (pixelShader, vertexShader);
        }

        if (vertexShader.Stage != 1
            || pixelShader.Stage != 2
            || !IndexedUiCompiler.TryClassify(
                vertex: vertexShader.Hash,
                pixel: pixelShader.Hash,
                variant: out var variant))
        {
            return false;
        }

        var dither = variant == IndexedUiVariant.Dithered;
        var dualAlpha = variant == IndexedUiVariant.DualAlphaMask;
        var usesSampler = IndexedUiUsesSampler(variant: variant);

        var requiredTextureSupport = usesSampler
            ? D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_SAMPLE
            : D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_LOAD;

        var stride = IndexedUiCompiler.VertexStride(variant: variant);
        var minimumConstantBytes = IndexedUiCompiler.VertexConstantBytes(variant: variant);
        var pixelConstantBytes = IndexedUiCompiler.PixelConstantBytes(variant: variant);

        if (!ExecuteGuestVertexFetch
            || _host == null
            || Host(value: self) == 0
            || *(uint*)(self + 0x10) != 0
            || state.Topology != IndexedUiTriangleListTopology
            || instances != 1
            || firstInstance != 0
            || indices == 0
            || indices % TriangleIndexCount != 0
            || state.Viewports is not { Length: 1 }
            || state.Scissors is not { Length: 1 }
            || state.Targets.Length != 1
            || state.Vertices.Count != 1
            || !state.Vertices.TryGetValue(
                key: 0,
                value: out var vertex)
            || vertex.FormatOrStride != stride
            || state.Index is not { } index
            || !TryPlanIndexedUpload(
                vertex: vertex,
                index: index,
                count: indices,
                first: first,
                baseVertex: baseVertex,
                plan: out var plan)
            || state.Graphics.Tables.Count != 1
            || !state.Graphics.Tables.TryGetValue(
                key: 0,
                value: out var table)
            || table == 0
            || table > ulong.MaxValue - 128
            || state.Graphics.Views.Count != 0
            || (usesSampler && state.Graphics.Constants.Count != 1)
            || state.MemoryBoundaries.Count > MaximumMemoryOperations - 2
            || state.HostViews.Count > MaximumCommandHostViews - 8)
        {
            return RejectIndexedUi(reason: "draw state or index/vertex range unsupported");
        }

        TextureSource? additionalTexture = null;
        uint? secondaryDepthPlane = null;
        ConstantDescriptor pc = default;

        if (pixelConstantBytes != 0
            && !TryReadConstantDescriptor(
                address: table + IndexedUiPixelConstantTableOffset,
                minimum: pixelConstantBytes,
                descriptor: out pc))
        {
            return RejectIndexedUi(reason: $"pixel CBV unavailable: expectedBytes={pixelConstantBytes}");
        }

        if (dither
            && (!TryGetTextureSource(
                    state: state,
                    handle: table,
                    source: out additionalTexture)
                || additionalTexture == null
                || !TryGetUiArray(source: additionalTexture)))
        {
            return RejectIndexedUi(reason: "dither array unavailable");
        }

        if (dualAlpha || variant == IndexedUiVariant.BatchedDualTexture)
        {
            if (!TryGetTextureSource(
                    state: state,
                    handle: table + IndexedUiTextureDescriptorBytes,
                    source: out additionalTexture)
                || additionalTexture == null)
            {
                return RejectIndexedUi(
                    reason:
                    $"{variant} secondary texture descriptor unresolved at table byte {IndexedUiTextureDescriptorBytes}");
            }

            var secondaryStorage = ((ResourceObject*)additionalTexture.Resource)->Description;

            if (variant == IndexedUiVariant.BatchedDualTexture
                && HostTextureViewFormats.TryGetDepthPlaneShaderView(
                    storage: secondaryStorage,
                    descriptor: additionalTexture.Description,
                    viewFormat: out var secondaryFormat))
            {
                secondaryDepthPlane = HostTextureViewFormats.DepthPlaneSubresource;
            }
            else if (!TryGetTextureView(
                         source: additionalTexture,
                         viewFormat: out secondaryFormat))
            {
                return RejectIndexedUi(
                    reason: DescribeIndexedUiTextureView(
                        binding: "secondary",
                        source: additionalTexture,
                        viewFormat: secondaryFormat));
            }

            if (!SupportsHostTextureAccess(
                    format: secondaryFormat,
                    requiredSupport: requiredTextureSupport))
            {
                return RejectIndexedUi(
                    reason: $"host secondary view format={secondaryFormat} does not support "
                    + $"{requiredTextureSupport}; descriptor={additionalTexture.Token}");
            }
        }

        var textureTable = table
            + (dither
                ? IndexedUiTextureDescriptorBytes
                : 0UL);

        if (!TryGetTextureSource(
                state: state,
                handle: textureTable,
                source: out var colorTexture)
            || colorTexture == null)
        {
            return RejectIndexedUi(reason: $"color descriptor unresolved at 0x{textureTable:X}");
        }

        if (!TryGetTextureView(
                source: colorTexture,
                viewFormat: out var viewFormat))
        {
            return RejectIndexedUi(
                reason: DescribeIndexedUiTextureView(
                    binding: "color",
                    source: colorTexture,
                    viewFormat: viewFormat));
        }

        if (!SupportsHostTextureAccess(
                format: viewFormat,
                requiredSupport: requiredTextureSupport))
        {
            return RejectIndexedUi(
                reason: $"host color view format={viewFormat} does not support {requiredTextureSupport}");
        }

        if (!TryReadConstantDescriptor(
                address: table + IndexedUiVertexConstantsOffset(variant: variant),
                minimum: minimumConstantBytes,
                descriptor: out var vc))
        {
            return RejectIndexedUi(reason: $"vertex CBV unavailable: expectedBytes={minimumConstantBytes}");
        }

        var vertexConstantBytes = IndexedUiVertexConstantBytes(
            variant: variant,
            descriptorSize: vc.Size);

        var pixelConstantOffset
            = (vertexConstantBytes + IndexedUiConstantAlignment - 1) & ~(IndexedUiConstantAlignment - 1);

        var vertexOffset = pixelConstantOffset + IndexedUiConstantAlignment;
        var additionalUploadBytes = vertexOffset - RectangleVertexOffset;

        plan = plan with
        {
            IndexOffset = plan.IndexOffset + additionalUploadBytes,
            Capacity = plan.Capacity + additionalUploadBytes
        };

        if ((ulong)plan.Capacity > UploadBudget || state.UploadBytes > UploadBudget - (ulong)plan.Capacity)
        {
            return RejectIndexedUi(reason: "upload budget");
        }

        D3D12_SAMPLER_DESC sampler = default;
        ulong samplerHandle = 0;
        DescriptorToken token = default;

        if (usesSampler
            && !TryResolveUiSampler(
                state: state,
                sampler: out sampler,
                handle: out samplerHandle,
                token: out token))
        {
            return RejectIndexedUi(
                reason:
                $"selected sampler unresolved: handle=0x{samplerHandle:X}; tokenKind={token.Kind}; id={token.Id}");
        }

        var pipeline = GetIndexedUiPipeline(
            state: state,
            metadata: metadata,
            variant: variant);

        if (pipeline == null)
        {
            return RejectIndexedUi(reason: "host PSO unavailable or output state unsupported");
        }

        if ((pipeline.ColorFormat == HostTextureViewFormats.A8Unorm && state.Depth.HasValue)
            || !TryResolveClear(
                self: self,
                handle: state.Targets[0],
                kind: 20,
                host: out var targetHost,
                cpuHandle: out var rtv,
                viewFormat: out var format,
                guestResource: out var target,
                reportFailure: true)
            || format != pipeline.ColorFormat)
        {
            return RejectIndexedUi(reason: "bound targets incompatible with the host PSO");
        }

        state.RetainObject(value: colorTexture.Resource);

        if (MaterializeHostResource(
                value: colorTexture.Resource,
                host: out var textureHost)
            < 0
            || textureHost == 0
            || textureHost == targetHost)
        {
            return RejectIndexedUi(reason: "native color source materialization or alias");
        }

        PlanarColorTextureBinding[] textures;

        if (additionalTexture != null)
        {
            state.RetainObject(value: additionalTexture.Resource);

            if (MaterializeHostResource(
                    value: additionalTexture.Resource,
                    host: out var additionalHost)
                < 0
                || additionalHost == 0
                || additionalHost == targetHost
                || (dither && additionalHost == textureHost))
            {
                return RejectIndexedUi(reason: "native secondary texture materialization or alias");
            }

            textures = dither
                ?
                [
                    new PlanarColorTextureBinding(
                        Source: additionalTexture,
                        Host: additionalHost),
                    new PlanarColorTextureBinding(
                        Source: colorTexture,
                        Host: textureHost)
                ]
                :
                [
                    new PlanarColorTextureBinding(
                        Source: colorTexture,
                        Host: textureHost),
                    new PlanarColorTextureBinding(
                        Source: additionalTexture,
                        Host: additionalHost,
                        DepthPlaneSubresource: secondaryDepthPlane)
                ];
        }
        else
        {
            textures =
            [
                new PlanarColorTextureBinding(
                    Source: colorTexture,
                    Host: textureHost)
            ];
        }

        var heap = (nint)0;
        var samplers = (nint)0;
        var upload = (nint)0;

        try
        {
            if (!CreateIndexedUiHeap(
                    kind: 0,
                    count: (uint)textures.Length,
                    heap: out heap)
                || (usesSampler
                    && !CreateIndexedUiHeap(
                        kind: 1,
                        count: 1,
                        heap: out samplers))
                || CreateHostResource(
                    description: HostBufferDescription(bytes: (ulong)plan.Capacity),
                    heapKind: 2,
                    state: GenericRead,
                    output: &upload)
                < 0
                || upload == 0)
            {
                return RejectIndexedUi(reason: "native descriptor or upload allocation");
            }

            var srvHeap = (ID3D12DescriptorHeap*)heap;
            var samplerHeap = (ID3D12DescriptorHeap*)samplers;
            var cpu = srvHeap->GetCPUDescriptorHandleForHeapStart();

            foreach (var texture in textures)
            {
                WriteHostTextureShaderView(
                    source: texture.Source,
                    host: texture.Host,
                    handle: cpu);

                cpu.ptr += _host->GetDescriptorHandleIncrementSize(DescriptorHeapType: 0);
            }

            D3D12_GPU_DESCRIPTOR_HANDLE samplerGpu = default;

            if (usesSampler)
            {
                sampler.MaxAnisotropy = Math.Clamp(
                    value: sampler.MaxAnisotropy,
                    min: 1U,
                    max: 16U);

                _host->CreateSampler(
                    pDesc: &sampler,
                    DestDescriptor: samplerHeap->GetCPUDescriptorHandleForHeapStart());

                samplerGpu = samplerHeap->GetGPUDescriptorHandleForHeapStart();
            }

            var gpu = ((ID3D12Resource*)upload)->GetGPUVirtualAddress();
            var srv = srvHeap->GetGPUDescriptorHandleForHeapStart();

            if (gpu == 0 || (gpu & 255) != 0 || srv.ptr == 0 || (usesSampler && samplerGpu.ptr == 0))
            {
                return RejectIndexedUi(reason: "native GPU addresses");
            }

            var deferred = new IndexedUiUpload(
                plan: plan,
                vertex: vertex.Address,
                table: table,
                textures: textures,
                vertexConstants: vc,
                pixelConstants: pc,
                samplerHandle: samplerHandle,
                samplerToken: token.Id,
                samplerKind: token.Kind,
                host: upload,
                target: target,
                generation: ((ResourceObject*)target)->Generation,
                variant: variant,
                colorFormat: format,
                vertexConstantBytes: vertexConstantBytes,
                pixelConstantOffset: pixelConstantOffset,
                vertexOffset: vertexOffset);

            state.HostViews.Add(item: heap);

            if (usesSampler)
            {
                state.HostViews.Add(item: samplers);
            }

            state.HostViews.Add(item: upload);
            heap = samplers = upload = 0;
            state.UploadBytes += (ulong)plan.Capacity;

            SealMemoryBoundary(
                self: self,
                state: state,
                write: null,
                wait: null,
                indexedUi: new IndexedUiBoundary(
                    Upload: deferred,
                    Complete: false));

            var list = Host(value: self);
            var commands = (ID3D12GraphicsCommandList*)list;
            var heaps = stackalloc nint[2];
            heaps[0] = (nint)srvHeap;
            heaps[1] = (nint)samplerHeap;
            var nativeRtv = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = rtv };

            var vb = new D3D12_VERTEX_BUFFER_VIEW
            {
                BufferLocation = gpu + (uint)vertexOffset, SizeInBytes = (uint)plan.VertexBytes, StrideInBytes = stride
            };

            var ib = new D3D12_INDEX_BUFFER_VIEW
            {
                BufferLocation = gpu + (uint)plan.IndexOffset, SizeInBytes = (uint)plan.IndexBytes,
                Format = (DXGI_FORMAT)plan.IndexFormat
            };

            TransitionHostResource(
                list: list,
                resource: targetHost,
                before: 0,
                after: 4);

            TransitionPlanarColorTextures(
                list: list,
                textures: textures,
                before: 0,
                after: 0x80);

            commands->SetDescriptorHeaps(
                NumDescriptorHeaps: usesSampler
                    ? 2U
                    : 1U,
                ppDescriptorHeaps: (ID3D12DescriptorHeap**)heaps);

            commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)pipeline.Pipeline);
            commands->SetGraphicsRootSignature(pRootSignature: (ID3D12RootSignature*)pipeline.Root);

            commands->SetGraphicsRootConstantBufferView(
                RootParameterIndex: 0,
                BufferLocation: gpu);

            commands->SetGraphicsRootConstantBufferView(
                RootParameterIndex: 1,
                BufferLocation: gpu + (uint)pixelConstantOffset);

            commands->SetGraphicsRootDescriptorTable(
                RootParameterIndex: 2,
                BaseDescriptor: srv);

            if (usesSampler)
            {
                commands->SetGraphicsRootDescriptorTable(
                    RootParameterIndex: 3,
                    BaseDescriptor: samplerGpu);
            }

            commands->IASetVertexBuffers(
                StartSlot: 0,
                NumViews: 1,
                pViews: &vb);

            commands->IASetIndexBuffer(pView: &ib);

            commands->OMSetRenderTargets(
                NumRenderTargetDescriptors: 1,
                pRenderTargetDescriptors: &nativeRtv,
                RTsSingleHandleToDescriptorRange: false,
                pDepthStencilDescriptor: null);

            RecordHostGpuCommand(
                self: self,
                operation: "indexed-ui DrawIndexedInstanced");

            commands->DrawIndexedInstanced(
                IndexCountPerInstance: indices,
                InstanceCount: 1,
                StartIndexLocation: 0,
                BaseVertexLocation: baseVertex,
                StartInstanceLocation: 0);

            commands->OMSetRenderTargets(
                NumRenderTargetDescriptors: 0,
                pRenderTargetDescriptors: null,
                RTsSingleHandleToDescriptorRange: false,
                pDepthStencilDescriptor: null);

            TransitionPlanarColorTextures(
                list: list,
                textures: textures,
                before: 0x80,
                after: 0);

            TransitionHostResource(
                list: list,
                resource: targetHost,
                before: 4,
                after: 0);

            SealMemoryBoundary(
                self: self,
                state: state,
                write: null,
                wait: null,
                indexedUi: new IndexedUiBoundary(
                    Upload: deferred,
                    Complete: true));

            if (format == HostTextureViewFormats.A8Unorm)
            {
                TraceGraphicsSuccess(
                    message:
                    $"[graphics] Indexed UI dithered A8 recorded: indices={indices}; samplerKind={token.Kind}.");
            }
            else if (dualAlpha)
            {
                TraceGraphicsSuccess(
                    message:
                    $"[graphics] Indexed UI dual alpha mask recorded: indices={indices}; samplerKind={token.Kind}.");
            }
            else if (variant == IndexedUiVariant.BatchedMask)
            {
                TraceGraphicsSuccess(
                    message:
                    $"[graphics] Indexed UI batched mask recorded: indices={indices}; vertexConstants={vertexConstantBytes}; samplerKind={token.Kind}.");
            }
            else if (variant == IndexedUiVariant.TransformedTexture)
            {
                TraceGraphicsSuccess(
                    message:
                    $"[graphics] Indexed UI transformed texture recorded: indices={indices}; samplerKind={token.Kind}.");
            }
            else
            {
                TraceGraphicsSuccess(
                    message:
                    $"[graphics] indexed-ui RECORDED: indices={indices}; stride={stride}; samplerKind={token.Kind}; dither={dither}; variant={variant}.");
            }

            return true;
        }
        finally
        {
            if (heap != 0)
            {
                _ = HostRelease(value: heap);
            }

            if (samplers != 0)
            {
                _ = HostRelease(value: samplers);
            }

            if (upload != 0)
            {
                _ = HostRelease(value: upload);
            }
        }
    }

    private static string DescribeIndexedUiTextureView(
        string binding,
        TextureSource source,
        uint viewFormat)
    {
        var description = ((ResourceObject*)source.Resource)->Description;

        var viewBytes = source.Description == null
            ? "default"
            : Convert.ToHexString(inArray: source.Description);

        return $"{binding} SRV: descriptor={source.Token}; storage={description.Format}; view={viewFormat}; "
            + $"dimension={description.Dimension}; extent={description.Width}x{description.Height}x{description.DepthOrArraySize}; "
            + $"mips={description.MipLevels}; layout=0x{description.Layout:X}; flags=0x{description.Flags:X}; desc={viewBytes}";
    }

    private static bool CreateIndexedUiHeap(
        uint kind,
        uint count,
        out nint heap)
    {
        var desc = new DescriptorHeapDescription { Kind = kind, Count = count, Flags = 1 };
        var iid = DescriptorHeapId;
        var native = (nint)0;

        var result =
            ((delegate* unmanaged[Stdcall]<nint, DescriptorHeapDescription*, Guid*, nint*, int>)Slot(
                value: (nint)_host,
                index: 14))(
                (nint)_host,
                &desc,
                &iid,
                &native);

        heap = native;

        return result >= 0 && heap != 0;
    }

    private static void ExecuteIndexedUiBoundary(
        nint queue,
        IndexedUiBoundary boundary,
        OrderedTextureUploads? ordered = null)
    {
        var upload = boundary.Upload;

        if (boundary.Complete)
        {
            if (Interlocked.CompareExchange(
                    location1: ref upload.Phase,
                    value: IndexedUiSkippedCompletion,
                    comparand: IndexedUiSkippedPreparation)
                == IndexedUiSkippedPreparation)
            {
                return;
            }

            if (Interlocked.CompareExchange(
                    location1: ref upload.Phase,
                    value: 2,
                    comparand: 1)
                != 1)
            {
                Environment.FailFast(message: "[graphics] indexed-ui completion without preparation.");
            }

            MarkGpuWrite(
                resource: upload.Target,
                queue: queue);

            Interlocked.Increment(location: ref _draws);

            if (upload.UnoccludedOriginalCoverage.HasValue)
            {
                var count = Interlocked.Increment(location: ref _unoccludedIndexedUiCompletions);

                if (count <= 4 || (count & (count - 1)) == 0)
                {
                    Console.Error.WriteLine(
                        value: $"[graphics] Indexed UI UNOCCLUDED PROBE GPU completed: count={count}; "
                        + "occlusion omitted; diagnostic output, not verified guest rendering.");
                }
            }
            else if (upload.ColorFormat == HostTextureViewFormats.A8Unorm)
            {
                TraceGraphicsSuccess(
                    message: "[graphics] Indexed UI dithered A8 GPU completed (visual content unverified).");
            }
            else if (upload.Variant == IndexedUiVariant.DualAlphaMask)
            {
                TraceGraphicsSuccess(
                    message: "[graphics] Indexed UI dual alpha mask GPU completed (visual content unverified).");
            }
            else if (upload.Variant == IndexedUiVariant.BatchedMask)
            {
                TraceGraphicsSuccess(
                    message: "[graphics] Indexed UI batched mask GPU completed (visual content unverified).");
            }
            else if (upload.Variant == IndexedUiVariant.BatchedDualTexture
                     && upload.Textures is [var _, { DepthPlaneSubresource: not null }])
            {
                TraceGraphicsSuccess(
                    message: "[graphics] Indexed UI batched dual texture with depth plane GPU completed.");
            }
            else if (upload.Variant == IndexedUiVariant.TransformedTexture)
            {
                TraceGraphicsSuccess(
                    message: "[graphics] Indexed UI transformed texture GPU completed (visual content unverified).");
            }
            else
            {
                TraceGraphicsSuccess(
                    message:
                    $"[graphics] indexed-ui GPU COMPLETED: dither={upload.Dither}; variant={upload.Variant} (visual content unverified).");
            }

            TraceColor(
                queue: queue,
                target: upload.Target,
                stage: "indexed-ui-output");

            return;
        }

        var pixelConstantBytes = IndexedUiCompiler.PixelConstantBytes(variant: upload.Variant);

        if (Interlocked.CompareExchange(
                location1: ref upload.Phase,
                value: 1,
                comparand: 0)
            != 0)
        {
            Environment.FailFast(message: "[graphics] indexed-ui draw requires reset before resubmission.");
        }

        if (!IsResource(value: upload.Target)
            || ((ResourceObject*)upload.Target)->Generation != upload.Generation
            || !upload.Textures.All(predicate: static t => IsTextureSourceCurrent(source: t.Source))
            || (IndexedUiUsesSampler(variant: upload.Variant)
                && (!TryReadMappingRecord(
                        address: upload.SamplerHandle,
                        result: out DescriptorToken sampler)
                    || sampler.Tag != DescriptorTag
                    || sampler.Id != upload.SamplerToken
                    || sampler.Kind != upload.SamplerKind))
            || !TryReadConstantDescriptor(
                address: upload.Table + IndexedUiVertexConstantsOffset(variant: upload.Variant),
                minimum: upload.VertexConstantBytes,
                descriptor: out var vc)
            || !MatchesConstantDescriptor(
                leftDescriptor: vc,
                rightDescriptor: upload.VertexConstants)
            || (pixelConstantBytes != 0
                && (!TryReadConstantDescriptor(
                        address: upload.Table + IndexedUiPixelConstantTableOffset,
                        minimum: pixelConstantBytes,
                        descriptor: out var pc)
                    || !MatchesConstantDescriptor(
                        leftDescriptor: pc,
                        rightDescriptor: upload.PixelConstants))))
        {
            RefuseDeferredDraw(reason: "indexed-ui submission source changed or invalid");
        }

        StageIndexedUiUpload(upload: upload);

        TraceIndexedUiSources(
            queue: queue,
            upload: upload);

        if (upload.UnoccludedOriginalCoverage is { } originalCoverage)
        {
            var count = Interlocked.Increment(location: ref _unoccludedIndexedUiPreparations);

            if (count <= 4 || (count & (count - 1)) == 0)
            {
                Console.Error.WriteLine(
                    value: $"[graphics] Indexed UI UNOCCLUDED PROBE prepared: count={count}; "
                    + $"presents={Interlocked.Read(location: ref _presentSuccesses)}; "
                    + $"originalOpacity={originalCoverage.Opacity:R}; selectionId={originalCoverage.SelectionId:R}; "
                    + "hostOpacity=1; original guest constants unchanged; occlusion omitted.");

                ReportTextureBackingFailure(
                    queue: queue,
                    textures: upload.Textures);
            }
        }

        var isDualTexture = upload.Variant == IndexedUiVariant.BatchedDualTexture;
        var texturesAreRead = !isDualTexture || upload.Coverage.RequiresTextures;

        if (isDualTexture && IndexedUiSourceTraceEnabled)
        {
            Console.Error.WriteLine(
                value: $"[graphics] Indexed UI coverage: threshold={upload.Coverage.Threshold:R}; "
                + $"opacity={upload.Coverage.Opacity:R}; selectionId={upload.Coverage.SelectionId:R}; "
                + $"requiresTextures={texturesAreRead}.");
        }

        if (texturesAreRead && EnableUnresolvedUiProducerProbe && IsUnresolvedIndexedUiProducerPair(upload: upload))
        {
            var count = Interlocked.Increment(location: ref _unresolvedIndexedUiDraws);

            if (count <= 4 || (count & (count - 1)) == 0)
            {
                Console.Error.WriteLine(
                    value: $"[graphics] Indexed UI producer probe: skipping unresolved draw #{count}; "
                    + $"variant={upload.Variant}; presents={Interlocked.Read(location: ref _presentSuccesses)}; "
                    + "both GPU-writable inputs have no tracked writer; output NOT produced.");

                ReportTextureBackingFailure(
                    queue: queue,
                    textures: upload.Textures);
            }

            Volatile.Write(
                location: ref upload.Phase,
                value: IndexedUiSkippedPreparation);

            return;
        }

        if (!TryPreparePlanarColorTextures(
                queue: queue,
                textures: upload.Textures,
                lookupEnabled: false,
                ordered: ordered,
                texturesAreRead: texturesAreRead))
        {
            MarkDeferredDrawPreparationOmitted(phase: ref upload.Phase);

            return;
        }

        TraceGraphicsSuccess(message: "[graphics] indexed-ui PREPARED.");
    }

    // Diagnostic only: match the captured color/depth pair, never generalize an
    // uninitialized GPU resource into valid CPU content or a fabricated producer.
    private static bool IsUnresolvedIndexedUiProducerPair(
        IndexedUiUpload upload)
    {
        if (upload.Variant != IndexedUiVariant.BatchedDualTexture
            || upload.Textures is not [var color, var depth]
            || color.DepthPlaneSubresource.HasValue
            || !depth.DepthPlaneSubresource.HasValue
            || GetResourceWriterQueue(resource: color.Source.Resource) != 0
            || GetResourceWriterQueue(resource: depth.Source.Resource) != 0)
        {
            return false;
        }

        var c = ((ResourceObject*)color.Source.Resource)->Description;
        var d = ((ResourceObject*)depth.Source.Resource)->Description;

        return c.Dimension == 3
            && d.Dimension == 3
            && c.Width == d.Width
            && c.Height == d.Height
            && c.Width > 0
            && c.Height > 0
            && c.DepthOrArraySize == 1
            && d.DepthOrArraySize == 1
            && c.MipLevels == 1
            && d.MipLevels == 1
            && c.SampleCount == 1
            && d.SampleCount == 1
            && c.Format == (uint)DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM
            && d.Format == (uint)DXGI_FORMAT.DXGI_FORMAT_R32G8X24_TYPELESS
            && (c.Flags & 7U) == 5U
            && (d.Flags & 7U) == 2U
            && c.Layout == 0
            && d.Layout == 0;
    }
}
