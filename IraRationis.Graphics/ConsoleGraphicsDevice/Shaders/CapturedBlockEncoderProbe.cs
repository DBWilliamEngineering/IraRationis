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
    private static void VerifyCapturedBlockEncoderGpu(nint queue)
    {
        VerifyCapturedBlockInputViewAdmission();

        var nativeFixture = Environment.GetEnvironmentVariable("IRX_NATIVE_BLOCK_PROBE_SHADER");

        if (!string.IsNullOrWhiteSpace(nativeFixture))
        {
            var nativeFile = new FileInfo(nativeFixture);

            if (!nativeFile.Exists || nativeFile.Length is 0 or > 8L << 20)
            {
                throw new InvalidDataException("Native block probe requires a local captured shader container.");
            }

            var nativeShader = File.ReadAllBytes(nativeFile.FullName);
            var nativeHash = Convert.ToHexString(SHA256.HashData(nativeShader));

            if (!NativeBlockProgramCompiler.IsSupportedContainer(nativeHash) ||
                !TryGetBlockEncoderLayout(nativeHash, nativeShader, out _))
            {
                throw new InvalidDataException("Native block probe shader identity or lowering refused.");
            }

            VerifyCapturedBlockEncoderExtentGpu(queue, 256, 3, 0, false, nativeHash);
            VerifyCapturedBlockEncoderExtentGpu(queue, 32, 1, 1, false, nativeHash);
            VerifyCapturedBlockEncoderExtentGpu(queue, 24, 1, 0, false, nativeHash);
            VerifyCapturedBlockEncoderExtentGpu(queue, 4, 1, 0, false, nativeHash);

            if (nativeHash != NativeBlockProgramCompiler.OpaqueBc1Container)
            {
                VerifyCapturedBlockEncoderExtentGpu(queue, 2, 1, 0, false, nativeHash);
                VerifyCapturedBlockEncoderExtentGpu(queue, 1, 1, 0, false, nativeHash);
            }
        }

        var bc7Fixture = Environment.GetEnvironmentVariable("IRX_BC7_PROBE_SHADER");

        if (!string.IsNullOrWhiteSpace(bc7Fixture))
        {
            var file = new FileInfo(bc7Fixture);

            if (!file.Exists || file.Length is 0 or > 8L << 20)
            {
                throw new InvalidDataException("BC7 probe requires a local captured shader container.");
            }

            var shader = File.ReadAllBytes(file.FullName);

            if (Convert.ToHexString(SHA256.HashData(shader)) != Bc7BlockEncoderCompiler.ContainerHash ||
                !TryGetBlockEncoderLayout(Bc7BlockEncoderCompiler.ContainerHash, shader, out _))
            {
                throw new InvalidDataException("BC7 probe shader identity or resource layout mismatch.");
            }

            var differentContainer = (byte[])shader.Clone();
            differentContainer[^1] ^= byte.MaxValue;

            if (TryGetBlockEncoderLayout(Bc7BlockEncoderCompiler.ContainerHash, differentContainer, out _))
            {
                throw new InvalidOperationException("BC7 encoder cache accepted a different container.");
            }

            VerifyCapturedBlockEncoderExtentGpu(queue, 32, 1, 1, true);
            VerifyCapturedBlockEncoderExtentGpu(queue, 4, 1, 0, true);
            VerifyCapturedBlockEncoderExtentGpu(queue, 1, 3, 0, true);

            const uint linear = HostTextureViewFormats.Rgba8Unorm;
            VerifyCapturedBlockEncoderExtentGpu(queue, 256, 3, 0, true, requestedInputFormat: linear);
            VerifyCapturedBlockEncoderExtentGpu(queue, 4, 1, 0, true, requestedInputFormat: linear);
            VerifyCapturedBlockEncoderExtentGpu(queue, 1, 3, 0, true, requestedInputFormat: linear);
        }

        if (!EnableCapturedBlockEncoder)
        {
            return;
        }

        VerifyCapturedBlockEncoderCoverage();
        VerifyCapturedBlockEncoderResourceAdmission();
        VerifyCapturedBlockEncoderExtentGpu(queue, 32, 0, 0);

        foreach (var width in new uint[] { 64, 24, 16, 8, 4, 2, 1 })
        {
            VerifyCapturedBlockEncoderExtentGpu(queue, width, 1, 1);
        }

        VerifyCapturedBlockEncoderExtentGpu(queue, 2, 10, 0);
        VerifyCapturedBlockEncoderExtentGpu(queue, 1, 11, 0);

        // Exact captured geometry and smaller linear mip tails; no guest binaries required.
        VerifyCapturedBlockEncoderExtentGpu(queue, 256, 3, 0, requestedInputFormat: HostTextureViewFormats.Rgba8Unorm);
        VerifyCapturedBlockEncoderExtentGpu(queue, 4, 1, 0, requestedInputFormat: HostTextureViewFormats.Rgba8Unorm);
        VerifyCapturedBlockEncoderExtentGpu(queue, 1, 1, 0, requestedInputFormat: HostTextureViewFormats.Rgba8Unorm);

        Console.WriteLine("[graphics-probe] IRX-BLOCK full and rounded dispatches passed selected-mip GPU readback " +
                          "(13 BC3 fixtures, 2 modes; not full native equivalence).");
    }

    private static void VerifyCapturedBlockEncoderCoverage()
    {
        Span<byte> constants = stackalloc byte[16];

        foreach (var width in new uint[] { 2048, 1024, 512, 256, 128, 64, 32, 24, 16, 8, 4, 2, 1 })
        {
            var blocks = (width + 3U) / 4U;
            var groups = (blocks + 7U) / 8U;

            if (!CapturedBlockEncoderCompiler.ValidateDispatchCoverage(width, width, blocks, blocks, groups, groups) ||
                CapturedBlockEncoderCompiler.ValidateDispatchCoverage(width, width, blocks, blocks, groups + 1, groups)
                ||
                CapturedBlockEncoderCompiler.ValidateDispatchCoverage(width, width, blocks + 1, blocks, groups, groups))
            {
                throw new InvalidOperationException($"block encoder coverage contract failed for {width}");
            }

            constants.Clear();
            BinaryPrimitives.WriteSingleLittleEndian(constants, 1.0f / width);

            if (!CapturedBlockEncoderCompiler.ValidateParameters(constants, width, width))
            {
                throw new InvalidOperationException($"block encoder reciprocal contract failed for {width}");
            }
        }

        if (CapturedBlockEncoderCompiler.ValidateDispatchCoverage(0, 0, 1, 1, 1, 1) ||
            CapturedBlockEncoderCompiler.ValidateDispatchCoverage(16, 8, 4, 2, 1, 1) ||
            CapturedBlockEncoderCompiler.ValidateDispatchCoverage(16, 16, 4, 4, 0, 1))
        {
            throw new InvalidOperationException("block encoder accepted invalid coverage");
        }

        Console.WriteLine(
            "[graphics-probe] IRX-BLOCK selected-mip coverage and reciprocal contracts passed (CPU only).");
    }

    private static void VerifyCapturedBlockEncoderResourceAdmission()
    {
        var source = RasterTexture(2048, 2048, 0xC00005);
        source.Format = 29;
        source.MipLevels = 12;
        var destination = RasterTexture(1, 1, 0x300004);
        destination.Format = 3;
        destination.Layout = 0x102;

        foreach (var mip in new uint[] { 9, 10, 11 })
        {
            if (!TryGetCapturedBlockGeometry(source, mip, destination, 0, 1, 1,
                    out var width, out var height, out var blocksX, out var blocksY, out var reason) ||
                width != 2048U >> (int)mip || height != width || blocksX != 1 || blocksY != 1)
            {
                throw new InvalidOperationException(
                    $"block encoder standalone UAV admission failed: mip={mip}; {reason}");
            }
        }

        if (TryGetCapturedBlockGeometry(source, 8, destination, 0, 1, 1, out _, out _, out _, out _, out _) ||
            TryGetCapturedBlockGeometry(source, 10, destination, 1, 1, 1, out _, out _, out _, out _, out _) ||
            TryGetCapturedBlockGeometry(source, 12, destination, 0, 1, 1, out _, out _, out _, out _, out _) ||
            TryGetCapturedBlockGeometry(source, 10, destination, 0, 2, 2, out _, out _, out _, out _, out _))
        {
            throw new InvalidOperationException("block encoder accepted an invalid mip or dispatch coverage");
        }

        destination.Flags = 0x300000;

        if (TryGetCapturedBlockGeometry(source, 10, destination, 0, 1, 1, out _, out _, out _, out _, out _))
        {
            throw new InvalidOperationException("block encoder accepted a resource without UAV access");
        }

        destination.Flags = 0x300006;

        if (TryGetCapturedBlockGeometry(source, 10, destination, 0, 1, 1, out _, out _, out _, out _, out _))
        {
            throw new InvalidOperationException("block encoder accepted a depth resource");
        }

        Console.WriteLine(
            "[graphics-probe] IRX-BLOCK standalone guest UAV admission and invalid-resource contracts passed.");
    }

    private static void VerifyCapturedBlockInputViewAdmission()
    {
        // Authored descriptor fields matching the captured view; no captured payload embedded.
        var descriptor = new byte[BlockEncoderViewBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(descriptor, HostTextureViewFormats.Rgba8Unorm);
        BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(4),
            (uint)D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D);
        BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(8), BlockEncoderDefaultMapping);
        BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(16), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(20), 1);

        if (!TryReadCapturedBlockInputView(descriptor, out var format, out var mip) ||
            format != HostTextureViewFormats.Rgba8Unorm || mip != 3)
        {
            throw new InvalidOperationException("Linear block encoder input view admission failed.");
        }

        var source = RasterTexture(2048, 2048, 0xC00005);
        source.Format = HostTextureViewFormats.Rgba8Unorm;
        source.MipLevels = 12;
        var destination = RasterTexture(64, 64, 0x300004);
        destination.Format = WideBlockOutputFormat;
        destination.Layout = 0x102;
        destination.MipLevels = 7;

        if (!TryGetCapturedBlockGeometry(source, mip, destination, 0, 8, 8,
                out var width, out var height, out var blocksX, out var blocksY, out var reason, format) ||
            width != 256 || height != 256 || blocksX != 64 || blocksY != 64 ||
            TryGetCapturedBlockGeometry(source, mip, destination, 0, 8, 8,
                out _, out _, out _, out _, out _))
        {
            throw new InvalidOperationException($"Linear block encoder geometry or format isolation failed: {reason}");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(descriptor, HostTextureViewFormats.Rgba8Srgb);

        if (!TryReadCapturedBlockInputView(descriptor, out var srgbFormat, out var srgbMip) ||
            srgbFormat != HostTextureViewFormats.Rgba8Srgb || srgbMip != mip)
        {
            throw new InvalidOperationException("Existing sRGB block input admission regressed.");
        }

        source.Format = HostTextureViewFormats.Rgba8Typeless;

        if (!TryGetCapturedBlockGeometry(source, mip, destination, 0, 8, 8,
                out _, out _, out _, out _, out _, format) ||
            !TryGetCapturedBlockGeometry(source, mip, destination, 0, 8, 8,
                out _, out _, out _, out _, out _, srgbFormat))
        {
            throw new InvalidOperationException("RGBA8 typeless storage rejected a compatible block input view.");
        }

        foreach (var offset in new[] { 0, 4, 8, 20, 24, 28 })
        {
            var invalid = (byte[])descriptor.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(invalid.AsSpan(offset), uint.MaxValue);

            if (TryReadCapturedBlockInputView(invalid, out _, out _))
            {
                throw new InvalidOperationException($"Invalid block input descriptor admitted at offset {offset}.");
            }
        }

        if (TryReadCapturedBlockInputView(descriptor[..^1], out _, out _) ||
            TryReadCapturedBlockInputView(null, out _, out _))
        {
            throw new InvalidOperationException("Invalid block descriptor length admitted.");
        }

        Console.WriteLine(
            "[graphics-probe] Block encoder typed views, storage compatibility, and rejection contracts passed.");
    }

    private static void VerifyCapturedBlockEncoderExtentGpu(nint queue, uint width, uint inputMip, uint outputMip,
        bool encodeBc7 = false, string? nativeHash = null, uint? requestedInputFormat = null)
    {
        var inputFormat = requestedInputFormat ??
                          (nativeHash == null ? HostTextureViewFormats.Rgba8Srgb : HostTextureViewFormats.Rgba8Unorm);
        var outputFormat = nativeHash == null ? WideBlockOutputFormat : GetBlockEncoderOutputFormat(nativeHash);
        var blockWords = outputFormat == NarrowBlockOutputFormat ? 2 : 4;
        var blockBytes = blockWords * sizeof(uint);
        var blocks = (width + 3U) / 4U;
        var groups = (blocks + 7U) / 8U;
        nint source = 0, output = 0, rtvs = 0, readback = 0;

        if (!SupportsHostTextureAccess(inputFormat, D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_GATHER))
        {
            throw new NotSupportedException($"block probe gather unavailable for input format={inputFormat}");
        }

        try
        {
            var from = RasterTexture(checked((int)(width << (int)inputMip)), checked((int)(width << (int)inputMip)), 1);
            from.Format = encodeBc7 ? HostTextureViewFormats.Rgba8Typeless : inputFormat;
            from.MipLevels = checked((ushort)(inputMip + 1));
            var to = RasterTexture(checked((int)(blocks << (int)outputMip)), checked((int)(blocks << (int)outputMip)),
                4);
            to.Format = outputFormat;
            to.MipLevels = checked((ushort)(outputMip + 1));
            CheckHostResult(CreateHostResource(from, 1, 0, &source), "block probe normalized input");
            CheckHostResult(CreateHostResource(to, 1, 0, &output), "block probe UINT output");
            RequireHostObject(source, "block probe normalized input");
            RequireHostObject(output, "block probe UINT output");
            rtvs = CreateEntityMaskProbeHeap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1);
            var rtv = ((ID3D12DescriptorHeap*)rtvs)->GetCPUDescriptorHandleForHeapStart();
            var view = new D3D12_RENDER_TARGET_VIEW_DESC
            {
                Format = (DXGI_FORMAT)(encodeBc7 ? HostTextureViewFormats.Rgba8Unorm : inputFormat),
                ViewDimension = D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2D
            };
            view.Anonymous.Texture2D.MipSlice = inputMip;
            _host->CreateRenderTargetView((ID3D12Resource*)source, &view, rtv);
            var desc = ((ID3D12Resource*)output)->GetDesc();
            D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint = default;
            ulong total = 0, rowBytes = 0;
            uint rows = 0;
            _host->GetCopyableFootprints(&desc, outputMip, 1, 0, &footprint, &rows, &rowBytes, &total);

            if (rows != blocks || rowBytes != (ulong)blocks * (uint)blockBytes
                               || footprint.Footprint.RowPitch < rowBytes ||
                               footprint.Offset > total || (ulong)(blocks - 1) * footprint.Footprint.RowPitch + rowBytes
                               > total - footprint.Offset)
            {
                throw new InvalidOperationException("block probe footprint mismatch");
            }

            CheckHostResult(CreateHostResource(HostBufferDescription(total), 3, CopyDestination, &readback),
                "block probe readback");
            RequireHostObject(readback, "block probe readback");
            Span<byte> constants = stackalloc byte[256];
            Span<int> expectedBc7Rgb = stackalloc int[3];
            var green = stackalloc float[4] { 0, 1, 0, 1 };
            var red = stackalloc float[4] { 1, 0, 0, 1 };

            for (var mode = 0; mode < 2; mode++)
            {
                constants.Clear();
                BinaryPrimitives.WriteSingleLittleEndian(constants, 1.0f / width);
                BinaryPrimitives.WriteSingleLittleEndian(constants[8..], mode);

                if (!CapturedBlockEncoderCompiler.ValidateParameters(constants[..16], width, width))
                {
                    throw new InvalidOperationException("block probe constant validation");
                }

                using var utility = AcquireUtilityContext(256, 2);
                MapPlanarColorUpload(utility.Upload, constants);
                var commands = (ID3D12GraphicsCommandList*)utility.List;
                TransitionHostResource(utility.List, source, 0, ColorPassTargetState, inputMip);
                var color = mode == 0 ? green : red;

                if (encodeBc7)
                {
                    ReadOnlySpan<byte> rawRgb = mode == 0 ? [64, 128, 192] : [200, 96, 48];
                    var srgbInput = inputFormat == HostTextureViewFormats.Rgba8Srgb;
                    var srgbOutput = mode == 1;

                    for (var channel = 0; channel < rawRgb.Length; channel++)
                    {
                        color[channel] = rawRgb[channel] / 255f;
                        expectedBc7Rgb[channel] = ExpectedBc7Color(rawRgb[channel], srgbInput, srgbOutput);
                    }
                }

                if (encodeBc7 && width == 4)
                {
                    for (var texel = 0; texel < 16; texel++)
                    {
                        var left = texel % 4;
                        var top = texel / 4;
                        var rect = new RECT { left = left, top = top, right = left + 1, bottom = top + 1 };
                        color[3] = (mode == 0 ? 15 - texel : texel) / 15f;
                        commands->ClearRenderTargetView(rtv, color, 1, &rect);
                    }
                }
                else
                {
                    commands->ClearRenderTargetView(rtv, color, 0, null);
                }

                TransitionHostResource(utility.List, source, ColorPassTargetState, 0, inputMip);
                RecordCapturedBlockDispatch(utility.List, utility.Heap, utility.Upload, source, output, inputMip,
                    outputMip, groups, groups, encodeBc7, nativeHash, inputFormat, outputFormat);
                TransitionHostResource(utility.List, output, 0, CopySource, outputMip);
                CopyEntityMaskProbePlane(commands, output, outputMip, readback, footprint);
                TransitionHostResource(utility.List, output, CopySource, 0, outputMip);
                utility.SubmitAndWait(queue);
                CheckHostResult(_host->GetDeviceRemovedReason(), "IRX block probe device status");
                var resource = (ID3D12Resource*)readback;
                var range = new D3D12_RANGE { End = checked((nuint)total) };
                void* mapped = null;
                CheckHostResult(resource->Map(0, &range, &mapped), "block probe map");

                try
                {
                    if (mapped == null)
                    {
                        throw new InvalidOperationException("block probe null map");
                    }

                    var expectedColor = mode == 0 ? 0x07e007e0U : 0xf800f800U;

                    for (var y = 0U; y < blocks; y++)
                    {
                        var row = (byte*)mapped + footprint.Offset + (ulong)y * footprint.Footprint.RowPitch;

                        for (var x = 0U; x < blocks; x++)
                        {
                            var words = new ReadOnlySpan<uint>((uint*)row + blockWords * x, blockWords);

                            if (nativeHash != null)
                            {
                                VerifyNativeBlockTexels(words, mode, outputFormat == NarrowBlockOutputFormat);
                            }
                            else if (encodeBc7)
                            {
                                VerifyBc7Mode6Texels(words, mode, width == 4, expectedBc7Rgb);
                            }
                            else if (words[0] != 0x0000ffff || words[1] != 0 || words[2] != expectedColor
                                     || words[3] != 0)
                            {
                                throw new InvalidOperationException(
                                    $"block probe packed output mismatch: width={width}; inputMip={inputMip}; outputMip={outputMip}; "
                                    +
                                    $"mode={mode}; ({x},{y}); {words[0]:X8} {words[1]:X8} {words[2]:X8} {words[3]:X8}.");
                            }
                        }
                    }
                }
                finally
                {
                    var written = default(D3D12_RANGE);
                    resource->Unmap(0, &written);
                }
            }

            Console.WriteLine(
                $"[graphics-probe] IRX-BLOCK {BlockEncoderName(encodeBc7, nativeHash)} passed GPU readback; "
                +
                $"{width}x{width} -> {blocks}x{blocks}; inputMip={inputMip}; outputMip={outputMip}; inputFormat={inputFormat}; groups={groups}x{groups}; 2 modes.");
        }
        catch (InvalidOperationException exception) when (encodeBc7)
        {
            throw new InvalidOperationException(
                $"BC7 probe failed for {width}x{width}, inputFormat={inputFormat}, inputMip={inputMip}, " +
                $"outputMip={outputMip}. {exception.Message}", exception);
        }
        finally
        {
            ReleaseHostObject(readback);
            ReleaseHostObject(rtvs);
            ReleaseHostObject(output);
            ReleaseHostObject(source);
        }
    }

    // Decode the actual compressed texels, not just the dispatch/fence result.
    // The authored solid-color fixtures are deliberately exact at the endpoints.
    private static void VerifyNativeBlockTexels(ReadOnlySpan<uint> words, int mode, bool narrow)
    {
        if (narrow)
        {
            var endpoint0 = words[0] & 0xffffU;
            var endpoint1 = words[0] >> 16;
            var expected = mode == 0 ? 0x07e0U : 0xf800U;

            for (var texel = 0; texel < 16; texel++)
            {
                var selector = (words[1] >> (2 * texel)) & 3U;

                // Solid endpoint colors must reproduce exactly. A selector that blends
                // identical endpoints is valid; transparent index 3 is not.
                if ((selector == 0 && endpoint0 == expected) || (selector == 1 && endpoint1 == expected) ||
                    (selector >= 2 && endpoint0 == expected && endpoint1 == expected && selector != 3))
                {
                    continue;
                }

                throw new InvalidOperationException(
                    $"BC1 solid probe mismatch at {texel}: {words[0]:X8} {words[1]:X8}.");
            }

            return;
        }

        // Two independent BC4 UNORM blocks: selector 0/1 select endpoints,
        // 2..7 follow the standard 8-entry / 6-entry interpolation rule.
        for (var channel = 0; channel < 2; channel++)
        {
            var block = words[channel * 2] | ((ulong)words[channel * 2 + 1] << 32);
            var a = (int)(block & 255U);
            var b = (int)((block >> 8) & 255U);
            var expected = channel == (mode == 0 ? 1 : 0) ? 255 : 0;

            for (var texel = 0; texel < 16; texel++)
            {
                var index = (int)((block >> (16 + 3 * texel)) & 7U);
                var decoded = index switch
                {
                    0 => a, 1 => b,
                    _ when a > b => ((8 - index) * a + (index - 1) * b) / 7,
                    6 => 0, 7 => 255,
                    _ => ((6 - index) * a + (index - 1) * b) / 5
                };

                if (Math.Abs(decoded - expected) > 1)
                {
                    throw new InvalidOperationException(
                        $"Two-channel block probe mismatch: channel={channel}; texel={texel}; decoded={decoded}.");
                }
            }
        }
    }

    private static int ExpectedBc7Color(byte channel, bool srgbInput, bool srgbOutput)
    {
        const double ChannelMaximum = byte.MaxValue;
        const double SrgbGain = 1.055;
        const double SrgbOffset = 0.055;
        const double LinearGain = 12.92;
        const double SrgbPower = 2.4;
        var value = channel / ChannelMaximum;

        if (srgbInput)
        {
            value = value <= 0.04045 ? value / LinearGain : Math.Pow((value + SrgbOffset) / SrgbGain, SrgbPower);
        }

        if (srgbOutput)
        {
            value = value <= 0.0031308 ? value * LinearGain : SrgbGain * Math.Pow(value, 1 / SrgbPower) - SrgbOffset;
        }

        return (int)Math.Round(value * ChannelMaximum);
    }

    private static void VerifyBc7Mode6Texels(ReadOnlySpan<uint> words, int mode, bool alphaRamp,
        ReadOnlySpan<int> expectedRgb = default)
    {
        const int TexelsPerBlock = 16;
        const int ModeBits = 7;
        const int EndpointBits = 7;
        const int EndpointParityStart = 63;
        const int IndexStart = 65;
        const int MaximumColorError = 2;
        const int MaximumRampError = 17;
        ReadOnlySpan<int> weights = [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64];
        var packed = words[0] | ((UInt128)words[1] << 32) | ((UInt128)words[2] << 64) |
                     ((UInt128)words[3] << 96);

        if (ExtractBc7Bits(packed, 0, ModeBits) != 1 << 6)
        {
            throw new InvalidOperationException($"BC7 probe expected Mode 6, got block {packed:X32}.");
        }

        var firstParity = ExtractBc7Bits(packed, EndpointParityStart, 1);
        var secondParity = ExtractBc7Bits(packed, EndpointParityStart + 1, 1);
        var cursor = IndexStart;

        for (var texel = 0; texel < TexelsPerBlock; texel++)
        {
            var indexWidth = texel == 0 ? 3 : 4;
            var weight = weights[ExtractBc7Bits(packed, cursor, indexWidth)];
            cursor += indexWidth;

            for (var component = 0; component < 4; component++)
            {
                var firstPosition = ModeBits + component * EndpointBits * 2;
                var first = (ExtractBc7Bits(packed, firstPosition, EndpointBits) << 1) | firstParity;
                var second = (ExtractBc7Bits(packed, firstPosition + EndpointBits, EndpointBits) << 1) | secondParity;
                var decoded = ((64 - weight) * first + weight * second + 32) >> 6;
                var expected = component < expectedRgb.Length
                    ? expectedRgb[component]
                    : component switch
                    {
                        0 => mode == 0 ? 0 : 255,
                        1 => mode == 0 ? 255 : 0,
                        2 => 0,
                        _ when alphaRamp => (mode == 0 ? TexelsPerBlock - 1 - texel : texel) * 17,
                        _ => 255
                    };
                var tolerance = alphaRamp && component == 3 ? MaximumRampError : MaximumColorError;

                if (Math.Abs(decoded - expected) > tolerance)
                {
                    throw new InvalidOperationException($"BC7 gradient error at texel {texel}, component {component}. "
                                                        +
                                                        $"Decoded {decoded}, expected {expected}, tolerance {tolerance}, "
                                                        +
                                                        $"mode {mode}, block {packed:X32}.");
                }
            }
        }
    }

    private static int ExtractBc7Bits(UInt128 block, int offset, int width)
    {
        return (int)((block >> offset) & ((1u << width) - 1u));
    }
}
