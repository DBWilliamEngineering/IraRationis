// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using IraRationis.Shaders.Compute;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyCapturedBlockEncoderGpu(nint queue)
    {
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

        Console.WriteLine("[graphics-probe] IRX-BLOCK full and rounded dispatches passed selected-mip GPU readback " +
                          "(10 fixtures, 2 modes; not full native equivalence).");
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

    private static void VerifyCapturedBlockEncoderExtentGpu(nint queue, uint width, uint inputMip, uint outputMip)
    {
        var blocks = (width + 3U) / 4U;
        var groups = (blocks + 7U) / 8U;
        nint source = 0, output = 0, rtvs = 0, readback = 0;

        try
        {
            var from = RasterTexture(checked((int)(width << (int)inputMip)), checked((int)(width << (int)inputMip)), 1);
            from.Format = 29;
            from.MipLevels = checked((ushort)(inputMip + 1));
            var to = RasterTexture(checked((int)(blocks << (int)outputMip)), checked((int)(blocks << (int)outputMip)),
                4);
            to.Format = 3;
            to.MipLevels = checked((ushort)(outputMip + 1));
            CheckHostResult(CreateHostResource(from, 1, 0, &source), "block probe SRGB input");
            CheckHostResult(CreateHostResource(to, 1, 0, &output), "block probe UINT output");
            RequireHostObject(source, "block probe SRGB input");
            RequireHostObject(output, "block probe UINT output");
            rtvs = CreateEntityMaskProbeHeap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1);
            var rtv = ((ID3D12DescriptorHeap*)rtvs)->GetCPUDescriptorHandleForHeapStart();
            var view = new D3D12_RENDER_TARGET_VIEW_DESC
            {
                Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM_SRGB,
                ViewDimension = D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2D
            };
            view.Anonymous.Texture2D.MipSlice = inputMip;
            _host->CreateRenderTargetView((ID3D12Resource*)source, &view, rtv);
            var desc = ((ID3D12Resource*)output)->GetDesc();
            D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint = default;
            ulong total = 0, rowBytes = 0;
            uint rows = 0;
            _host->GetCopyableFootprints(&desc, outputMip, 1, 0, &footprint, &rows, &rowBytes, &total);

            if (rows != blocks || rowBytes != (ulong)blocks * 16 || footprint.Footprint.RowPitch < rowBytes ||
                footprint.Offset > total || (ulong)(blocks - 1) * footprint.Footprint.RowPitch + rowBytes
                > total - footprint.Offset)
            {
                throw new InvalidOperationException("block probe footprint mismatch");
            }

            CheckHostResult(CreateHostResource(HostBufferDescription(total), 3, CopyDestination, &readback),
                "block probe readback");
            RequireHostObject(readback, "block probe readback");
            Span<byte> constants = stackalloc byte[256];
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
                commands->ClearRenderTargetView(rtv, mode == 0 ? green : red, 0, null);
                TransitionHostResource(utility.List, source, ColorPassTargetState, 0, inputMip);
                RecordCapturedBlockDispatch(utility.List, utility.Heap, utility.Upload, source, output, inputMip,
                    outputMip, groups, groups);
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
                            var words = new ReadOnlySpan<uint>((uint*)row + 4 * x, 4);

                            if (words[0] != 0x0000ffff || words[1] != 0 || words[2] != expectedColor || words[3] != 0)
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

            Console.WriteLine($"[graphics-probe] IRX-BLOCK constant-color BC3 packed UINT outputs passed GPU readback; "
                              +
                              $"{width}x{width} -> {blocks}x{blocks}; inputMip={inputMip}; outputMip={outputMip}; groups={groups}x{groups}; 2 modes.");
        }
        finally
        {
            ReleaseHostObject(readback);
            ReleaseHostObject(rtvs);
            ReleaseHostObject(output);
            ReleaseHostObject(source);
        }
    }
}
