// /*
//  * @file CapturedBlockEncoderProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\CapturedBlockEncoderProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file CapturedBlockEncoderProbe.cs
 * @description Checks texture encoder resource admission and decodes GPU readbacks against authored texels.
 * @author Damon William
 * @date 2026-12-02
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Buffers.Binary;
using System.Security.Cryptography;
using IraRationis.Graphics.Resources;
using IraRationis.Shaders.Compute;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyCapturedBlockEncoderGpu(
        nint queue)
    {
        VerifyCapturedBlockInputViewAdmission();

        var nativeFixture = Environment.GetEnvironmentVariable(variable: "IRX_NATIVE_BLOCK_PROBE_SHADER");

        if (!string.IsNullOrWhiteSpace(value: nativeFixture))
        {
            var nativeFile = new FileInfo(fileName: nativeFixture);

            if (!nativeFile.Exists || nativeFile.Length is 0 or > 8L << 20)
            {
                throw new InvalidDataException(
                    message: "Native block probe requires a local captured shader container.");
            }

            var nativeShader = File.ReadAllBytes(path: nativeFile.FullName);
            var nativeHash = Convert.ToHexString(inArray: SHA256.HashData(source: nativeShader));

            if (!NativeBlockProgramCompiler.IsSupportedContainer(hash: nativeHash)
                || !TryGetBlockEncoderLayout(
                    hash: nativeHash,
                    shaderBytes: nativeShader,
                    layout: out var _))
            {
                throw new InvalidDataException(message: "Native block probe shader identity or lowering refused.");
            }

            VerifyCapturedBlockEncoderExtentGpu(
                queue: queue,
                width: 256,
                inputMip: 3,
                outputMip: 0,
                encodeBc7: false,
                nativeHash: nativeHash);

            VerifyCapturedBlockEncoderExtentGpu(
                queue: queue,
                width: 32,
                inputMip: 1,
                outputMip: 1,
                encodeBc7: false,
                nativeHash: nativeHash);

            VerifyCapturedBlockEncoderExtentGpu(
                queue: queue,
                width: 24,
                inputMip: 1,
                outputMip: 0,
                encodeBc7: false,
                nativeHash: nativeHash);

            VerifyCapturedBlockEncoderExtentGpu(
                queue: queue,
                width: 4,
                inputMip: 1,
                outputMip: 0,
                encodeBc7: false,
                nativeHash: nativeHash);

            if (nativeHash != NativeBlockProgramCompiler.OpaqueBc1Container)
            {
                VerifyCapturedBlockEncoderExtentGpu(
                    queue: queue,
                    width: 2,
                    inputMip: 1,
                    outputMip: 0,
                    encodeBc7: false,
                    nativeHash: nativeHash);

                VerifyCapturedBlockEncoderExtentGpu(
                    queue: queue,
                    width: 1,
                    inputMip: 1,
                    outputMip: 0,
                    encodeBc7: false,
                    nativeHash: nativeHash);
            }
        }

        var bc7Fixture = Environment.GetEnvironmentVariable(variable: "IRX_BC7_PROBE_SHADER");

        if (!string.IsNullOrWhiteSpace(value: bc7Fixture))
        {
            var file = new FileInfo(fileName: bc7Fixture);

            if (!file.Exists || file.Length is 0 or > 8L << 20)
            {
                throw new InvalidDataException(message: "BC7 probe requires a local captured shader container.");
            }

            var shader = File.ReadAllBytes(path: file.FullName);

            if (Convert.ToHexString(inArray: SHA256.HashData(source: shader)) != Bc7BlockEncoderCompiler.ContainerHash
                || !TryGetBlockEncoderLayout(
                    hash: Bc7BlockEncoderCompiler.ContainerHash,
                    shaderBytes: shader,
                    layout: out var _))
            {
                throw new InvalidDataException(message: "BC7 probe shader identity or resource layout mismatch.");
            }

            var differentContainer = (byte[])shader.Clone();
            differentContainer[^1] ^= byte.MaxValue;

            if (TryGetBlockEncoderLayout(
                    hash: Bc7BlockEncoderCompiler.ContainerHash,
                    shaderBytes: differentContainer,
                    layout: out var _))
            {
                throw new InvalidOperationException(message: "BC7 encoder cache accepted a different container.");
            }

            VerifyCapturedBlockEncoderExtentGpu(
                queue: queue,
                width: 32,
                inputMip: 1,
                outputMip: 1,
                encodeBc7: true);

            VerifyCapturedBlockEncoderExtentGpu(
                queue: queue,
                width: 4,
                inputMip: 1,
                outputMip: 0,
                encodeBc7: true);

            VerifyCapturedBlockEncoderExtentGpu(
                queue: queue,
                width: 1,
                inputMip: 3,
                outputMip: 0,
                encodeBc7: true);

            const uint linear = HostTextureViewFormats.Rgba8Unorm;

            VerifyCapturedBlockEncoderExtentGpu(
                queue: queue,
                width: 256,
                inputMip: 3,
                outputMip: 0,
                encodeBc7: true,
                requestedInputFormat: linear);

            VerifyCapturedBlockEncoderExtentGpu(
                queue: queue,
                width: 4,
                inputMip: 1,
                outputMip: 0,
                encodeBc7: true,
                requestedInputFormat: linear);

            VerifyCapturedBlockEncoderExtentGpu(
                queue: queue,
                width: 1,
                inputMip: 3,
                outputMip: 0,
                encodeBc7: true,
                requestedInputFormat: linear);
        }

        if (!EnableCapturedBlockEncoder)
        {
            return;
        }

        VerifyCapturedBlockEncoderCoverage();
        VerifyCapturedBlockEncoderResourceAdmission();

        VerifyCapturedBlockEncoderExtentGpu(
            queue: queue,
            width: 32,
            inputMip: 0,
            outputMip: 0);

        foreach (var width in new uint[] { 64, 24, 16, 8, 4, 2, 1 })
        {
            VerifyCapturedBlockEncoderExtentGpu(
                queue: queue,
                width: width,
                inputMip: 1,
                outputMip: 1);
        }

        VerifyCapturedBlockEncoderExtentGpu(
            queue: queue,
            width: 2,
            inputMip: 10,
            outputMip: 0);

        VerifyCapturedBlockEncoderExtentGpu(
            queue: queue,
            width: 1,
            inputMip: 11,
            outputMip: 0);

        // Exact captured geometry and smaller linear mip tails; no guest binaries required.
        VerifyCapturedBlockEncoderExtentGpu(
            queue: queue,
            width: 256,
            inputMip: 3,
            outputMip: 0,
            requestedInputFormat: HostTextureViewFormats.Rgba8Unorm);

        VerifyCapturedBlockEncoderExtentGpu(
            queue: queue,
            width: 4,
            inputMip: 1,
            outputMip: 0,
            requestedInputFormat: HostTextureViewFormats.Rgba8Unorm);

        VerifyCapturedBlockEncoderExtentGpu(
            queue: queue,
            width: 1,
            inputMip: 1,
            outputMip: 0,
            requestedInputFormat: HostTextureViewFormats.Rgba8Unorm);

        Console.WriteLine(
            value: "[graphics-probe] IRX-BLOCK full and rounded dispatches passed selected-mip GPU readback "
            + "(13 BC3 fixtures, 2 modes; not full native equivalence).");
    }

    private static void VerifyCapturedBlockEncoderCoverage()
    {
        Span<byte> constants = stackalloc byte[16];

        foreach (var width in new uint[] { 2048, 1024, 512, 256, 128, 64, 32, 24, 16, 8, 4, 2, 1 })
        {
            var blocks = (width + 3U) / 4U;
            var groups = (blocks + 7U) / 8U;

            if (!CapturedBlockEncoderCompiler.ValidateDispatchCoverage(
                    width: width,
                    height: width,
                    outputWidth: blocks,
                    outputHeight: blocks,
                    groupsX: groups,
                    groupsY: groups)
                || CapturedBlockEncoderCompiler.ValidateDispatchCoverage(
                    width: width,
                    height: width,
                    outputWidth: blocks,
                    outputHeight: blocks,
                    groupsX: groups + 1,
                    groupsY: groups)
                || CapturedBlockEncoderCompiler.ValidateDispatchCoverage(
                    width: width,
                    height: width,
                    outputWidth: blocks + 1,
                    outputHeight: blocks,
                    groupsX: groups,
                    groupsY: groups))
            {
                throw new InvalidOperationException(message: $"block encoder coverage contract failed for {width}");
            }

            constants.Clear();

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: constants,
                value: 1.0f / width);

            if (!CapturedBlockEncoderCompiler.ValidateParameters(
                    data: constants,
                    width: width,
                    height: width))
            {
                throw new InvalidOperationException(message: $"block encoder reciprocal contract failed for {width}");
            }
        }

        if (CapturedBlockEncoderCompiler.ValidateDispatchCoverage(
                width: 0,
                height: 0,
                outputWidth: 1,
                outputHeight: 1,
                groupsX: 1,
                groupsY: 1)
            || CapturedBlockEncoderCompiler.ValidateDispatchCoverage(
                width: 16,
                height: 8,
                outputWidth: 4,
                outputHeight: 2,
                groupsX: 1,
                groupsY: 1)
            || CapturedBlockEncoderCompiler.ValidateDispatchCoverage(
                width: 16,
                height: 16,
                outputWidth: 4,
                outputHeight: 4,
                groupsX: 0,
                groupsY: 1))
        {
            throw new InvalidOperationException(message: "block encoder accepted invalid coverage");
        }

        Console.WriteLine(
            value: "[graphics-probe] IRX-BLOCK selected-mip coverage and reciprocal contracts passed (CPU only).");
    }

    private static void VerifyCapturedBlockEncoderResourceAdmission()
    {
        var source = RasterTexture(
            width: 2048,
            height: 2048,
            flags: 0xC00005);

        source.Format = 29;
        source.MipLevels = 12;

        var destination = RasterTexture(
            width: 1,
            height: 1,
            flags: 0x300004);

        destination.Format = 3;
        destination.Layout = 0x102;

        foreach (var mip in new uint[] { 9, 10, 11 })
        {
            if (!TryGetCapturedBlockGeometry(
                    source: source,
                    inputMip: mip,
                    destination: destination,
                    outputMip: 0,
                    groupsX: 1,
                    groupsY: 1,
                    width: out var width,
                    height: out var height,
                    outputWidth: out var blocksX,
                    outputHeight: out var blocksY,
                    reason: out var reason)
                || width != 2048U >> (int)mip
                || height != width
                || blocksX != 1
                || blocksY != 1)
            {
                throw new InvalidOperationException(
                    message: $"block encoder standalone UAV admission failed: mip={mip}; {reason}");
            }
        }

        if (TryGetCapturedBlockGeometry(
                source: source,
                inputMip: 8,
                destination: destination,
                outputMip: 0,
                groupsX: 1,
                groupsY: 1,
                width: out var _,
                height: out var _,
                outputWidth: out var _,
                outputHeight: out var _,
                reason: out var _)
            || TryGetCapturedBlockGeometry(
                source: source,
                inputMip: 10,
                destination: destination,
                outputMip: 1,
                groupsX: 1,
                groupsY: 1,
                width: out var _,
                height: out var _,
                outputWidth: out var _,
                outputHeight: out var _,
                reason: out var _)
            || TryGetCapturedBlockGeometry(
                source: source,
                inputMip: 12,
                destination: destination,
                outputMip: 0,
                groupsX: 1,
                groupsY: 1,
                width: out var _,
                height: out var _,
                outputWidth: out var _,
                outputHeight: out var _,
                reason: out var _)
            || TryGetCapturedBlockGeometry(
                source: source,
                inputMip: 10,
                destination: destination,
                outputMip: 0,
                groupsX: 2,
                groupsY: 2,
                width: out var _,
                height: out var _,
                outputWidth: out var _,
                outputHeight: out var _,
                reason: out var _))
        {
            throw new InvalidOperationException(message: "block encoder accepted an invalid mip or dispatch coverage");
        }

        destination.Flags = 0x300000;

        if (TryGetCapturedBlockGeometry(
                source: source,
                inputMip: 10,
                destination: destination,
                outputMip: 0,
                groupsX: 1,
                groupsY: 1,
                width: out var _,
                height: out var _,
                outputWidth: out var _,
                outputHeight: out var _,
                reason: out var _))
        {
            throw new InvalidOperationException(message: "block encoder accepted a resource without UAV access");
        }

        destination.Flags = 0x300006;

        if (TryGetCapturedBlockGeometry(
                source: source,
                inputMip: 10,
                destination: destination,
                outputMip: 0,
                groupsX: 1,
                groupsY: 1,
                width: out var _,
                height: out var _,
                outputWidth: out var _,
                outputHeight: out var _,
                reason: out var _))
        {
            throw new InvalidOperationException(message: "block encoder accepted a depth resource");
        }

        Console.WriteLine(
            value: "[graphics-probe] IRX-BLOCK standalone guest UAV admission and invalid-resource contracts passed.");
    }

    private static void VerifyCapturedBlockInputViewAdmission()
    {
        // Authored descriptor fields matching the captured view; no captured payload embedded.
        var descriptor = new byte[BlockEncoderViewBytes];

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: descriptor,
            value: HostTextureViewFormats.Rgba8Unorm);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: descriptor.AsSpan(start: 4),
            value: (uint)D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: descriptor.AsSpan(start: 8),
            value: BlockEncoderDefaultMapping);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: descriptor.AsSpan(start: 16),
            value: 3);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: descriptor.AsSpan(start: 20),
            value: 1);

        if (!TryReadCapturedBlockInputView(
                descriptor: descriptor,
                format: out var format,
                mip: out var mip)
            || format != HostTextureViewFormats.Rgba8Unorm
            || mip != 3)
        {
            throw new InvalidOperationException(message: "Linear block encoder input view admission failed.");
        }

        var source = RasterTexture(
            width: 2048,
            height: 2048,
            flags: 0xC00005);

        source.Format = HostTextureViewFormats.Rgba8Unorm;
        source.MipLevels = 12;

        var destination = RasterTexture(
            width: 64,
            height: 64,
            flags: 0x300004);

        destination.Format = WideBlockOutputFormat;
        destination.Layout = 0x102;
        destination.MipLevels = 7;

        if (!TryGetCapturedBlockGeometry(
                source: source,
                inputMip: mip,
                destination: destination,
                outputMip: 0,
                groupsX: 8,
                groupsY: 8,
                width: out var width,
                height: out var height,
                outputWidth: out var blocksX,
                outputHeight: out var blocksY,
                reason: out var reason,
                inputFormat: format)
            || width != 256
            || height != 256
            || blocksX != 64
            || blocksY != 64
            || TryGetCapturedBlockGeometry(
                source: source,
                inputMip: mip,
                destination: destination,
                outputMip: 0,
                groupsX: 8,
                groupsY: 8,
                width: out var _,
                height: out var _,
                outputWidth: out var _,
                outputHeight: out var _,
                reason: out var _))
        {
            throw new InvalidOperationException(
                message: $"Linear block encoder geometry or format isolation failed: {reason}");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: descriptor,
            value: HostTextureViewFormats.Rgba8Srgb);

        if (!TryReadCapturedBlockInputView(
                descriptor: descriptor,
                format: out var srgbFormat,
                mip: out var srgbMip)
            || srgbFormat != HostTextureViewFormats.Rgba8Srgb
            || srgbMip != mip)
        {
            throw new InvalidOperationException(message: "Existing sRGB block input admission regressed.");
        }

        source.Format = HostTextureViewFormats.Rgba8Typeless;

        if (!TryGetCapturedBlockGeometry(
                source: source,
                inputMip: mip,
                destination: destination,
                outputMip: 0,
                groupsX: 8,
                groupsY: 8,
                width: out var _,
                height: out var _,
                outputWidth: out var _,
                outputHeight: out var _,
                reason: out var _,
                inputFormat: format)
            || !TryGetCapturedBlockGeometry(
                source: source,
                inputMip: mip,
                destination: destination,
                outputMip: 0,
                groupsX: 8,
                groupsY: 8,
                width: out var _,
                height: out var _,
                outputWidth: out var _,
                outputHeight: out var _,
                reason: out var _,
                inputFormat: srgbFormat))
        {
            throw new InvalidOperationException(
                message: "RGBA8 typeless storage rejected a compatible block input view.");
        }

        foreach (var offset in new[] { 0, 4, 8, 20, 24, 28 })
        {
            var invalid = (byte[])descriptor.Clone();

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: invalid.AsSpan(start: offset),
                value: uint.MaxValue);

            if (TryReadCapturedBlockInputView(
                    descriptor: invalid,
                    format: out var _,
                    mip: out var _))
            {
                throw new InvalidOperationException(
                    message: $"Invalid block input descriptor admitted at offset {offset}.");
            }
        }

        if (TryReadCapturedBlockInputView(
                descriptor: descriptor[..^1],
                format: out var _,
                mip: out var _)
            || TryReadCapturedBlockInputView(
                descriptor: null,
                format: out var _,
                mip: out var _))
        {
            throw new InvalidOperationException(message: "Invalid block descriptor length admitted.");
        }

        Console.WriteLine(
            value:
            "[graphics-probe] Block encoder typed views, storage compatibility, and rejection contracts passed.");
    }

    private static void VerifyCapturedBlockEncoderExtentGpu(
        nint queue,
        uint width,
        uint inputMip,
        uint outputMip,
        bool encodeBc7 = false,
        string? nativeHash = null,
        uint? requestedInputFormat = null)
    {
        var inputFormat = requestedInputFormat
            ?? (nativeHash == null
                ? HostTextureViewFormats.Rgba8Srgb
                : HostTextureViewFormats.Rgba8Unorm);

        var outputFormat = nativeHash == null
            ? WideBlockOutputFormat
            : GetBlockEncoderOutputFormat(hash: nativeHash);

        var blockWords = outputFormat == NarrowBlockOutputFormat
            ? 2
            : 4;

        var blockBytes = blockWords * sizeof(uint);
        var blocks = (width + 3U) / 4U;
        var groups = (blocks + 7U) / 8U;
        nint source = 0, output = 0, rtvs = 0, readback = 0;

        if (!SupportsHostTextureAccess(
                format: inputFormat,
                requiredSupport: D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_GATHER))
        {
            throw new NotSupportedException(message: $"block probe gather unavailable for input format={inputFormat}");
        }

        try
        {
            var from = RasterTexture(
                width: checked((int)(width << (int)inputMip)),
                height: checked((int)(width << (int)inputMip)),
                flags: 1);

            from.Format = encodeBc7
                ? HostTextureViewFormats.Rgba8Typeless
                : inputFormat;

            from.MipLevels = checked((ushort)(inputMip + 1));

            var to = RasterTexture(
                width: checked((int)(blocks << (int)outputMip)),
                height: checked((int)(blocks << (int)outputMip)),
                flags: 4);

            to.Format = outputFormat;
            to.MipLevels = checked((ushort)(outputMip + 1));

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: from,
                    heapKind: 1,
                    state: 0,
                    output: &source),
                operation: "block probe normalized input");

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: to,
                    heapKind: 1,
                    state: 0,
                    output: &output),
                operation: "block probe UINT output");

            RequireHostObject(
                value: source,
                name: "block probe normalized input");

            RequireHostObject(
                value: output,
                name: "block probe UINT output");

            rtvs = CreateEntityMaskProbeHeap(
                type: D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV,
                count: 1);

            var rtv = ((ID3D12DescriptorHeap*)rtvs)->GetCPUDescriptorHandleForHeapStart();

            var view = new D3D12_RENDER_TARGET_VIEW_DESC
            {
                Format = (DXGI_FORMAT)(encodeBc7
                    ? HostTextureViewFormats.Rgba8Unorm
                    : inputFormat),
                ViewDimension = D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2D
            };

            view.Anonymous.Texture2D.MipSlice = inputMip;

            _host->CreateRenderTargetView(
                pResource: (ID3D12Resource*)source,
                pDesc: &view,
                DestDescriptor: rtv);

            var desc = ((ID3D12Resource*)output)->GetDesc();
            D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint = default;
            ulong total = 0, rowBytes = 0;
            uint rows = 0;

            _host->GetCopyableFootprints(
                pResourceDesc: &desc,
                FirstSubresource: outputMip,
                NumSubresources: 1,
                BaseOffset: 0,
                pLayouts: &footprint,
                pNumRows: &rows,
                pRowSizeInBytes: &rowBytes,
                pTotalBytes: &total);

            if (rows != blocks
                || rowBytes != (ulong)blocks * (uint)blockBytes
                || footprint.Footprint.RowPitch < rowBytes
                || footprint.Offset > total
                || (ulong)(blocks - 1) * footprint.Footprint.RowPitch + rowBytes
                > total - footprint.Offset)
            {
                throw new InvalidOperationException(message: "block probe footprint mismatch");
            }

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: total),
                    heapKind: 3,
                    state: CopyDestination,
                    output: &readback),
                operation: "block probe readback");

            RequireHostObject(
                value: readback,
                name: "block probe readback");

            Span<byte> constants = stackalloc byte[256];
            Span<int> expectedBc7Rgb = stackalloc int[3];
            var green = stackalloc float[4] { 0, 1, 0, 1 };
            var red = stackalloc float[4] { 1, 0, 0, 1 };

            for (var mode = 0; mode < 2; mode++)
            {
                constants.Clear();

                BinaryPrimitives.WriteSingleLittleEndian(
                    destination: constants,
                    value: 1.0f / width);

                BinaryPrimitives.WriteSingleLittleEndian(
                    destination: constants[8..],
                    value: mode);

                if (!CapturedBlockEncoderCompiler.ValidateParameters(
                        data: constants[..16],
                        width: width,
                        height: width))
                {
                    throw new InvalidOperationException(message: "block probe constant validation");
                }

                using var utility = AcquireUtilityContext(
                    uploadBytes: 256,
                    descriptorCount: 2);

                MapPlanarColorUpload(
                    host: utility.Upload,
                    snapshot: constants);

                var commands = (ID3D12GraphicsCommandList*)utility.List;

                TransitionHostResource(
                    list: utility.List,
                    resource: source,
                    before: 0,
                    after: ColorPassTargetState,
                    subresource: inputMip);

                var color = mode == 0
                    ? green
                    : red;

                if (encodeBc7)
                {
                    ReadOnlySpan<byte> rawRgb = mode == 0
                        ? [64, 128, 192]
                        : [200, 96, 48];

                    var srgbInput = inputFormat == HostTextureViewFormats.Rgba8Srgb;
                    var srgbOutput = mode == 1;

                    for (var channel = 0; channel < rawRgb.Length; channel++)
                    {
                        color[channel] = rawRgb[index: channel] / 255f;

                        expectedBc7Rgb[index: channel] = ExpectedBc7Color(
                            channel: rawRgb[index: channel],
                            srgbInput: srgbInput,
                            srgbOutput: srgbOutput);
                    }
                }

                if (encodeBc7 && width == 4)
                {
                    for (var texel = 0; texel < 16; texel++)
                    {
                        var left = texel % 4;
                        var top = texel / 4;
                        var rect = new RECT { left = left, top = top, right = left + 1, bottom = top + 1 };

                        color[3] = (mode == 0
                                ? 15 - texel
                                : texel)
                            / 15f;

                        commands->ClearRenderTargetView(
                            RenderTargetView: rtv,
                            ColorRGBA: color,
                            NumRects: 1,
                            pRects: &rect);
                    }
                }
                else
                {
                    commands->ClearRenderTargetView(
                        RenderTargetView: rtv,
                        ColorRGBA: color,
                        NumRects: 0,
                        pRects: null);
                }

                TransitionHostResource(
                    list: utility.List,
                    resource: source,
                    before: ColorPassTargetState,
                    after: 0,
                    subresource: inputMip);

                RecordCapturedBlockDispatch(
                    list: utility.List,
                    heapValue: utility.Heap,
                    upload: utility.Upload,
                    input: source,
                    output: output,
                    inputMip: inputMip,
                    outputMip: outputMip,
                    groupsX: groups,
                    groupsY: groups,
                    encodeBc7: encodeBc7,
                    nativeHash: nativeHash,
                    inputFormat: inputFormat,
                    outputFormat: outputFormat);

                TransitionHostResource(
                    list: utility.List,
                    resource: output,
                    before: 0,
                    after: CopySource,
                    subresource: outputMip);

                CopyEntityMaskProbePlane(
                    commands: commands,
                    resource: output,
                    plane: outputMip,
                    readback: readback,
                    footprint: footprint);

                TransitionHostResource(
                    list: utility.List,
                    resource: output,
                    before: CopySource,
                    after: 0,
                    subresource: outputMip);

                utility.SubmitAndWait(queue: queue);

                CheckHostResult(
                    resultCode: _host->GetDeviceRemovedReason(),
                    operation: "IRX block probe device status");

                var resource = (ID3D12Resource*)readback;
                var range = new D3D12_RANGE { End = checked((nuint)total) };
                void* mapped = null;

                CheckHostResult(
                    resultCode: resource->Map(
                        Subresource: 0,
                        pReadRange: &range,
                        ppData: &mapped),
                    operation: "block probe map");

                try
                {
                    if (mapped == null)
                    {
                        throw new InvalidOperationException(message: "block probe null map");
                    }

                    var expectedColor = mode == 0
                        ? 0x07e007e0U
                        : 0xf800f800U;

                    for (var y = 0U; y < blocks; y++)
                    {
                        var row = (byte*)mapped + footprint.Offset + (ulong)y * footprint.Footprint.RowPitch;

                        for (var x = 0U; x < blocks; x++)
                        {
                            var words = new ReadOnlySpan<uint>(
                                pointer: (uint*)row + blockWords * x,
                                length: blockWords);

                            if (nativeHash != null)
                            {
                                VerifyNativeBlockTexels(
                                    words: words,
                                    mode: mode,
                                    narrow: outputFormat == NarrowBlockOutputFormat);
                            }
                            else if (encodeBc7)
                            {
                                VerifyBc7Mode6Texels(
                                    words: words,
                                    mode: mode,
                                    alphaRamp: width == 4,
                                    expectedRgb: expectedBc7Rgb);
                            }
                            else if (words[index: 0] != 0x0000ffff
                                     || words[index: 1] != 0
                                     || words[index: 2] != expectedColor
                                     || words[index: 3] != 0)
                            {
                                throw new InvalidOperationException(
                                    message:
                                    $"block probe packed output mismatch: width={width}; inputMip={inputMip}; outputMip={outputMip}; "
                                    + $"mode={mode}; ({x},{y}); {words[index: 0]:X8} {words[index: 1]:X8} {words[index: 2]:X8} {words[index: 3]:X8}.");
                            }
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

            Console.WriteLine(
                value:
                $"[graphics-probe] IRX-BLOCK {BlockEncoderName(encodeBc7: encodeBc7, nativeHash: nativeHash)} passed GPU readback; "
                + $"{width}x{width} -> {blocks}x{blocks}; inputMip={inputMip}; outputMip={outputMip}; inputFormat={inputFormat}; groups={groups}x{groups}; 2 modes.");
        }
        catch (InvalidOperationException exception) when (encodeBc7)
        {
            throw new InvalidOperationException(
                message: $"BC7 probe failed for {width}x{width}, inputFormat={inputFormat}, inputMip={inputMip}, "
                + $"outputMip={outputMip}. {exception.Message}",
                innerException: exception);
        }
        finally
        {
            ReleaseHostObject(value: readback);
            ReleaseHostObject(value: rtvs);
            ReleaseHostObject(value: output);
            ReleaseHostObject(value: source);
        }
    }

    // Decode the actual compressed texels, not just the dispatch/fence result.
    // The authored solid-color fixtures are deliberately exact at the endpoints.
    private static void VerifyNativeBlockTexels(
        ReadOnlySpan<uint> words,
        int mode,
        bool narrow)
    {
        if (narrow)
        {
            var endpoint0 = words[index: 0] & 0xffffU;
            var endpoint1 = words[index: 0] >> 16;

            var expected = mode == 0
                ? 0x07e0U
                : 0xf800U;

            for (var texel = 0; texel < 16; texel++)
            {
                var selector = (words[index: 1] >> (2 * texel)) & 3U;

                // Solid endpoint colors must reproduce exactly. A selector that blends
                // identical endpoints is valid; transparent index 3 is not.
                if ((selector == 0 && endpoint0 == expected)
                    || (selector == 1 && endpoint1 == expected)
                    || (selector >= 2 && endpoint0 == expected && endpoint1 == expected && selector != 3))
                {
                    continue;
                }

                throw new InvalidOperationException(
                    message: $"BC1 solid probe mismatch at {texel}: {words[index: 0]:X8} {words[index: 1]:X8}.");
            }

            return;
        }

        // Two independent BC4 UNORM blocks: selector 0/1 select endpoints,
        // 2..7 follow the standard 8-entry / 6-entry interpolation rule.
        for (var channel = 0; channel < 2; channel++)
        {
            var block = words[index: channel * 2] | ((ulong)words[index: channel * 2 + 1] << 32);
            var a = (int)(block & 255U);
            var b = (int)((block >> 8) & 255U);

            var expected = channel
                == (mode == 0
                    ? 1
                    : 0)
                    ? 255
                    : 0;

            for (var texel = 0; texel < 16; texel++)
            {
                var index = (int)((block >> (16 + 3 * texel)) & 7U);

                var decoded = index switch
                {
                    0 => a, 1 => b,
                    var _ when a > b => ((8 - index) * a + (index - 1) * b) / 7,
                    6 => 0, 7 => 255,
                    var _ => ((6 - index) * a + (index - 1) * b) / 5
                };

                if (Math.Abs(value: decoded - expected) > 1)
                {
                    throw new InvalidOperationException(
                        message:
                        $"Two-channel block probe mismatch: channel={channel}; texel={texel}; decoded={decoded}.");
                }
            }
        }
    }

    private static int ExpectedBc7Color(
        byte channel,
        bool srgbInput,
        bool srgbOutput)
    {
        const double channelMaximum = byte.MaxValue;
        const double srgbGain = 1.055;
        const double srgbOffset = 0.055;
        const double linearGain = 12.92;
        const double srgbPower = 2.4;
        var value = channel / channelMaximum;

        if (srgbInput)
        {
            value = value <= 0.04045
                ? value / linearGain
                : Math.Pow(
                    x: (value + srgbOffset) / srgbGain,
                    y: srgbPower);
        }

        if (srgbOutput)
        {
            value = value <= 0.0031308
                ? value * linearGain
                : srgbGain
                * Math.Pow(
                    x: value,
                    y: 1 / srgbPower)
                - srgbOffset;
        }

        return (int)Math.Round(a: value * channelMaximum);
    }

    private static void VerifyBc7Mode6Texels(
        ReadOnlySpan<uint> words,
        int mode,
        bool alphaRamp,
        ReadOnlySpan<int> expectedRgb = default)
    {
        const int texelsPerBlock = 16;
        const int modeBits = 7;
        const int endpointBits = 7;
        const int endpointParityStart = 63;
        const int indexStart = 65;
        const int maximumColorError = 2;
        const int maximumRampError = 17;
        ReadOnlySpan<int> weights = [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64];

        var packed = words[index: 0]
            | ((UInt128)words[index: 1] << 32)
            | ((UInt128)words[index: 2] << 64)
            | ((UInt128)words[index: 3] << 96);

        if (ExtractBc7Bits(
                block: packed,
                offset: 0,
                width: modeBits)
            != 1 << 6)
        {
            throw new InvalidOperationException(message: $"BC7 probe expected Mode 6, got block {packed:X32}.");
        }

        var firstParity = ExtractBc7Bits(
            block: packed,
            offset: endpointParityStart,
            width: 1);

        var secondParity = ExtractBc7Bits(
            block: packed,
            offset: endpointParityStart + 1,
            width: 1);

        var cursor = indexStart;

        for (var texel = 0; texel < texelsPerBlock; texel++)
        {
            var indexWidth = texel == 0
                ? 3
                : 4;

            var weight = weights[index: ExtractBc7Bits(
                block: packed,
                offset: cursor,
                width: indexWidth)];

            cursor += indexWidth;

            for (var component = 0; component < 4; component++)
            {
                var firstPosition = modeBits + component * endpointBits * 2;

                var first = (ExtractBc7Bits(
                            block: packed,
                            offset: firstPosition,
                            width: endpointBits)
                        << 1)
                    | firstParity;

                var second = (ExtractBc7Bits(
                            block: packed,
                            offset: firstPosition + endpointBits,
                            width: endpointBits)
                        << 1)
                    | secondParity;

                var decoded = ((64 - weight) * first + weight * second + 32) >> 6;

                var expected = component < expectedRgb.Length
                    ? expectedRgb[index: component]
                    : component switch
                    {
                        0 => mode == 0
                            ? 0
                            : 255,
                        1 => mode == 0
                            ? 255
                            : 0,
                        2 => 0,
                        var _ when alphaRamp => (mode == 0
                                ? texelsPerBlock - 1 - texel
                                : texel)
                            * 17,
                        var _ => 255
                    };

                var tolerance = alphaRamp && component == 3
                    ? maximumRampError
                    : maximumColorError;

                if (Math.Abs(value: decoded - expected) > tolerance)
                {
                    throw new InvalidOperationException(
                        message: $"BC7 gradient error at texel {texel}, component {component}. "
                        + $"Decoded {decoded}, expected {expected}, tolerance {tolerance}, "
                        + $"mode {mode}, block {packed:X32}.");
                }
            }
        }
    }

    private static int ExtractBc7Bits(
        UInt128 block,
        int offset,
        int width)
    {
        return (int)((block >> offset) & ((1u << width) - 1u));
    }
}
