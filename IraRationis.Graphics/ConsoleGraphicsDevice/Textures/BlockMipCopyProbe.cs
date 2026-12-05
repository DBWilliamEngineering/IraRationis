// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Compute;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyBlockCopyContracts()
    {
        VerifyBlockRegionContracts();

        var source = RasterTexture(64, 64, 4);
        source.Format = 3;
        var destination = RasterTexture(2048, 2048, 0);
        destination.Format = 77;
        destination.MipLevels = 12;

        if (!BlockCopyPolicy.TryPlan(source, 0, destination, 3, out var plan) ||
            plan.RowBytes != 1024 || plan.Rows != 64 || !plan.RequiresBridge ||
            BlockCopyPolicy.TryPlan(source, 0, destination, 2, out _) ||
            BlockCopyPolicy.TryPlan(source, 1, destination, 3, out _) ||
            BlockCopyPolicy.TryPlan(source, 0, destination, 12, out _))
        {
            throw new InvalidOperationException("IRX block copy 64x64 UINT to 256x256 BC3 contract failed.");
        }

        source.Format = 17;
        destination.Format = 71;

        if (!BlockCopyPolicy.TryPlan(source, 0, destination, 3, out var bc1) || bc1.RowBytes != 512)
        {
            throw new InvalidOperationException("IRX 64-bit BC1 block copy contract failed.");
        }

        destination.Format = 77;

        if (BlockCopyPolicy.TryPlan(source, 0, destination, 3, out _))
        {
            throw new InvalidOperationException("IRX block copy accepted unequal block sizes.");
        }

        source = RasterTexture(1, 1, 4);
        source.Format = 3;
        destination = RasterTexture(4, 4, 0);
        destination.Format = 98;
        destination.MipLevels = 3;

        if (!BlockCopyPolicy.TryPlan(source, 0, destination, 2, out var tail) ||
            tail.RowBytes != 16 || tail.Rows != 1 || tail.DestinationWidth != 1 ||
            !tail.RequiresBridge)
        {
            throw new InvalidOperationException("IRX block copy BC7 tail mip contract failed.");
        }

        destination.DepthOrArraySize = 2;

        if (!BlockCopyPolicy.TryPlan(source, 0, destination, 5, out _) ||
            BlockCopyPolicy.TryPlan(source, 0, destination, 6, out _))
        {
            throw new InvalidOperationException("IRX block copy array subresource bounds failed.");
        }

        var history = new GpuWriteRangeHistory(2);

        if (!history.TryAdd(100, 10) || !history.TryAdd(120, 10) || history.TryAdd(140, 10) ||
            !history.TryAdd(110, 10) || !history.TryAdd(140, 10) || !history.TryAdd(100, 30) ||
            !history.Overlaps(129, 1) || history.Overlaps(130, 10) || !history.Overlaps(140, 1) ||
            history.TryAdd(ulong.MaxValue - 1, 2) || !history.Overlaps(ulong.MaxValue - 1, 2))
        {
            throw new InvalidOperationException("IRX writable address history union or capacity contract failed.");
        }

        if (!history.TryGetOverlap(129, 1, out var first) || first != (100UL, 130UL) ||
            !history.TryGetOverlap(135, 6, out var second) || second != (140UL, 150UL) ||
            !history.TryGetOverlap(105, 45, out var spanning) || spanning != first ||
            history.TryGetOverlap(130, 10, out _) || history.TryGetOverlap(150, 1, out _) ||
            history.TryGetOverlap(0, 1, out _) || history.TryGetOverlap(100, 0, out _) ||
            history.TryGetOverlap(ulong.MaxValue - 1, 2, out _) || !history.Overlaps(0, 1))
        {
            throw new InvalidOperationException("IRX writable address history diagnostic query contract failed.");
        }

        Console.WriteLine("[graphics-probe] GPU-writable history overlap evidence contracts passed (CPU only).");

        Console.WriteLine(
            "[graphics-probe] IRX block copy shape, mip/slice and writable-range contracts passed (CPU only).");
    }

    private static void VerifyBlockMipCopyGpu(nint queue, nint allocator)
    {
        VerifyBlockCopyContracts();
        VerifyBlockMipCopyExtentGpu(queue, allocator, 16, 1);

        foreach (var mip in new uint[] { 1, 2, 3, 4, 5 })
        {
            VerifyBlockMipCopyExtentGpu(queue, allocator, 32, mip);
        }

        Console.WriteLine(
            "[graphics-probe] IRX-BC-COPY selected mip and BC3 tail GPU byte readback passed (6 fixtures).");

        if (EnableCapturedBlockEncoder && AllowDecorationDiagnostics)
        {
            VerifyBlockMipCopyExtentGpu(queue, allocator, 2048, 10, true, DXGI_FORMAT.DXGI_FORMAT_BC3_UNORM_SRGB);
            VerifyBlockMipCopyExtentGpu(queue, allocator, 2048, 11, true, DXGI_FORMAT.DXGI_FORMAT_BC3_UNORM_SRGB);
            Console.WriteLine(
                "[graphics-probe] IRX-BLOCK standalone encoder -> BC3 SRGB copy and diagnostic ownership passed (2 fixtures).");
        }

        if (BlockEncoderTranslations.ContainsKey(Bc7BlockEncoderCompiler.ContainerHash))
        {
            var capture = ReadBlockEncoderReplayFixture();
            VerifyBlockMipCopyExtentGpu(queue, allocator, 32, 3, true, DXGI_FORMAT.DXGI_FORMAT_BC7_UNORM_SRGB, capture);
            VerifyBlockMipCopyExtentGpu(queue, allocator, 32, 5, true, DXGI_FORMAT.DXGI_FORMAT_BC7_UNORM_SRGB, capture);

            foreach (var mip in new uint[] { 3, 10, 11 })
            {
                VerifyBlockMipCopyExtentGpu(queue, allocator, 2048, mip, true, DXGI_FORMAT.DXGI_FORMAT_BC7_UNORM,
                    capture);
            }
        }
    }

    private static void VerifyBlockMipCopyExtentGpu(nint queue, nint allocator, uint baseWidth, uint targetMip,
        bool encode = false, DXGI_FORMAT destinationFormat = DXGI_FORMAT.DXGI_FORMAT_BC3_UNORM,
        (byte[] Shader, byte[] Root)? capture = null)
    {
        var encodeBc7 = encode &&
                        destinationFormat is DXGI_FORMAT.DXGI_FORMAT_BC7_UNORM
                            or DXGI_FORMAT.DXGI_FORMAT_BC7_UNORM_SRGB;
        var inputFormat = destinationFormat == DXGI_FORMAT.DXGI_FORMAT_BC7_UNORM
            ? HostTextureViewFormats.Rgba8Unorm
            : HostTextureViewFormats.Rgba8Srgb;
        var width = Math.Max(1U, baseWidth >> (int)targetMip);
        var blocks = (width + 3U) / 4U;
        var rowBytes = checked((int)blocks * 16);
        // Different packed words per block expose wrong row pitch or unintended conversion.
        var sourceDescription = RasterTexture(checked((int)blocks), checked((int)blocks), 4);
        sourceDescription.Format = WideBlockOutputFormat;

        if (encode)
        {
            sourceDescription.Layout = 0x102;
            sourceDescription.Flags = 0x300004;
        }

        var destinationDescription = RasterTexture(checked((int)baseWidth), checked((int)baseWidth), 0);
        destinationDescription.Format = (uint)destinationFormat;
        destinationDescription.MipLevels = checked((ushort)(targetMip + 1));
        nint source = 0, destination = 0, guestList = 0, readback = 0;

        try
        {
            source = CreateTransferProbeResource(sourceDescription);
            destination = CreateTransferProbeResource(destinationDescription);
            CheckHostResult(MaterializeHostResource(source, out var sourceHost), "IRX BC copy probe source");
            CheckHostResult(MaterializeHostResource(destination, out var destinationHost),
                "IRX BC copy probe destination");
            RequireHostObject(sourceHost, "IRX BC copy probe source");
            RequireHostObject(destinationHost, "IRX BC copy probe destination");
            var sourceFootprint = GetBlockCopyFootprint(sourceHost, 0, blocks, (uint)rowBytes, out var sourceBytes);
            var targetFootprint =
                GetBlockCopyFootprint(destinationHost, targetMip, blocks, (uint)rowBytes, out var targetBytes);
            var expected = encodeBc7 ? Array.Empty<byte>() : new byte[checked((int)blocks * rowBytes)];
            var listId = HostListId;
            var direct = (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT;
            CheckHostResult(NewList(0, direct, allocator, 0, &listId, &guestList), "IRX BC copy probe list");
            RequireHostObject(guestList, "IRX BC copy probe list");
            var dispatchData =
                stackalloc byte[BlockEncoderProbeTableBytes + CapturedBlockEncoderCompiler.ConstantBytes];

            if (capture is { } fixture)
            {
                RecordBlockEncoderReplay(queue, guestList, source, baseWidth, targetMip, inputFormat, dispatchData,
                    fixture);

                if (GetResourceWriterQueue(source) != 0)
                {
                    throw new InvalidOperationException("IRX block encoder published before submission.");
                }
            }
            else if (encode)
            {
                VerifyAndProduceStandaloneEncodedBlocks(queue, source, sourceHost, baseWidth, targetMip, expected,
                    encodeBc7, inputFormat);
            }
            else
            {
                for (var index = 0; index < expected.Length / 16; index++)
                {
                    var block = expected.AsSpan(index * 16, 16);
                    BinaryPrimitives.WriteUInt32LittleEndian(block, 0x0000FFFFU - (uint)index * 0x0101U);
                    BinaryPrimitives.WriteUInt32LittleEndian(block[4..], (uint)index * 0x01020304U);
                    BinaryPrimitives.WriteUInt32LittleEndian(block[8..], 0x07E0F800U - (uint)index);
                    BinaryPrimitives.WriteUInt32LittleEndian(block[12..], (uint)index * 0x11111111U);
                }

                var uploadBytes = new byte[checked((int)sourceBytes)];

                for (var row = 0; row < (int)blocks; row++)
                {
                    expected.AsSpan(row * rowBytes, rowBytes)
                        .CopyTo(uploadBytes.AsSpan(row * (int)sourceFootprint.Footprint.RowPitch));
                }

                using (var upload = AcquireUtilityContext(sourceBytes, 0))
                {
                    MapPlanarColorUpload(upload.Upload, uploadBytes);
                    var commands = (ID3D12GraphicsCommandList*)upload.List;
                    var from = new D3D12_TEXTURE_COPY_LOCATION
                    {
                        pResource = (ID3D12Resource*)upload.Upload,
                        Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT,
                        PlacedFootprint = sourceFootprint
                    };
                    var to = new D3D12_TEXTURE_COPY_LOCATION
                    {
                        pResource = (ID3D12Resource*)sourceHost,
                        Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX,
                        SubresourceIndex = 0
                    };
                    TransitionHostResource(upload.List, sourceHost, 0, CopyDestination);
                    commands->CopyTextureRegion(&to, 0, 0, 0, &from, null);
                    TransitionHostResource(upload.List, sourceHost, CopyDestination, 0);
                    upload.SubmitAndWait(queue);
                }

                MarkGpuWrite(source, queue);
            }

            var sourceLocation = new LinearCopyLocation { Resource = source, SubresourceIndex = 0 };
            var destinationLocation = new LinearCopyLocation { Resource = destination, SubresourceIndex = targetMip };
            var region = new LinearCopyBox { Right = blocks, Bottom = blocks, Back = 1 };
            delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, nint, nint, uint, void>
                copy = &CopyTextureGuestX;
            copy(guestList, (nint)(&destinationLocation), 0, 0, 0, (nint)(&sourceLocation), (nint)(&region), 0);

            if (GetColorSubresourceWriter(destination, targetMip) != 0)
            {
                throw new InvalidOperationException("IRX block copy published before submission.");
            }

            delegate* unmanaged[Stdcall]<nint, int> close = &CloseList;
            CheckHostResult(close(guestList), "IRX BC copy probe close");
            SubmitWithCommandMemory(queue, guestList, Host(guestList));

            if (capture.HasValue && GetResourceWriterQueue(source) != queue)
            {
                throw new InvalidOperationException("IRX BC7 output was not published before its ordered copy.");
            }

            if (encode && !encodeBc7)
            {
                if (GetColorSubresourceWriter(destination, targetMip) != 0 ||
                    GetResourceWriterQueue(destination) != 0 ||
                    !TryReadDecorationProducer(destination, targetMip, queue, out var diagnostic) || !diagnostic ||
                    TryReadDecorationProducer(destination, 0, queue, out _))
                {
                    throw new InvalidOperationException(
                        "IRX encoded copy lost diagnostic provenance or published unrelated mip ownership.");
                }
            }
            else if (GetColorSubresourceWriter(destination, targetMip) != queue ||
                     GetColorSubresourceWriter(destination, 0) != 0 || GetResourceWriterQueue(destination) != 0)
            {
                throw new InvalidOperationException("IRX block copy published incorrect mip ownership.");
            }

            CheckHostResult(CreateHostResource(HostBufferDescription(targetBytes), 3, CopyDestination, &readback),
                "IRX BC copy probe readback");
            RequireHostObject(readback, "IRX BC copy probe readback");

            using (var consumer = AcquireUtilityContext(0, 0))
            {
                TransitionHostResource(consumer.List, destinationHost, 0, CopySource, targetMip);
                CopyEntityMaskProbePlane((ID3D12GraphicsCommandList*)consumer.List, destinationHost, targetMip,
                    readback,
                    targetFootprint);
                TransitionHostResource(consumer.List, destinationHost, CopySource, 0, targetMip);
                consumer.SubmitAndWait(queue);
                CheckHostResult(_host->GetDeviceRemovedReason(), "IRX BC copy probe device status");
            }

            var nativeReadback = (ID3D12Resource*)readback;
            var range = new D3D12_RANGE { End = checked((nuint)targetBytes) };
            void* mapped = null;
            CheckHostResult(nativeReadback->Map(0, &range, &mapped), "IRX BC copy readback map");

            try
            {
                if (mapped == null)
                {
                    throw new InvalidOperationException("IRX BC copy null readback.");
                }

                for (var row = 0; row < (int)blocks; row++)
                {
                    var address = (byte*)mapped + row * (int)targetFootprint.Footprint.RowPitch;

                    if (encodeBc7)
                    {
                        for (var blockIndex = 0; blockIndex < (int)blocks; blockIndex++)
                        {
                            var words = new ReadOnlySpan<uint>((uint*)address + blockIndex * 4, 4);
                            VerifyBc7Mode6Texels(words, 0, false);
                        }
                    }
                    else if (!new ReadOnlySpan<byte>(address, rowBytes).SequenceEqual(
                                 expected.AsSpan(row * rowBytes, rowBytes)))
                    {
                        throw new InvalidOperationException($"IRX BC copy packed bytes differ at row {row}.");
                    }
                }
            }
            finally
            {
                var written = default(D3D12_RANGE);
                nativeReadback->Unmap(0, &written);
            }

            Console.WriteLine(
                $"[graphics-probe] IRX-BC-COPY CopyTextureRegionX packed UINT -> {(encodeBc7 ? "BC7" : "BC3")} mip GPU readback passed; "
                +
                $"{blocks}x{blocks} -> {width}x{width}; mip={targetMip}; encoder={encode}; " +
                $"destinationFormat={destinationFormat}; guestDispatch={capture.HasValue}.");
        }
        finally
        {
            ReleaseHostObject(readback);
            ReleaseProbe(ref guestList);
            ReleaseProbe(ref destination);
            ReleaseProbe(ref source);
        }
    }

    private static void VerifyAndProduceStandaloneEncodedBlocks(nint queue, nint outputResource, nint outputHost,
        uint baseWidth, uint inputMip, Span<byte> expected, bool encodeBc7, uint inputFormat)
    {
        var width = Math.Max(1U, baseWidth >> (int)inputMip);
        var blocks = (width + 3U) / 4U;
        var groups = (blocks + 7U) / 8U;
        var from = RasterTexture(checked((int)baseWidth), checked((int)baseWidth), 1);
        from.Format = inputFormat;
        from.MipLevels = checked((ushort)(inputMip + 1));
        var to = ((ResourceObject*)outputResource)->Description;

        if (!TryGetCapturedBlockGeometry(from, inputMip, to, 0, groups, groups,
                out _, out _, out _, out _, out var reason, inputFormat))
        {
            throw new InvalidOperationException($"IRX combined fixture admission refused: {reason}");
        }

        nint sourceHost = 0, rtvs = 0;

        try
        {
            CheckHostResult(CreateHostResource(from, 1, 0, &sourceHost), "IRX combined fixture RGBA8 source");
            RequireHostObject(sourceHost, "IRX combined fixture RGBA8 source");
            rtvs = CreateEntityMaskProbeHeap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1);
            var rtv = ((ID3D12DescriptorHeap*)rtvs)->GetCPUDescriptorHandleForHeapStart();
            var view = new D3D12_RENDER_TARGET_VIEW_DESC
            {
                Format = (DXGI_FORMAT)inputFormat,
                ViewDimension = D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2D
            };
            view.Anonymous.Texture2D.MipSlice = inputMip;
            _host->CreateRenderTargetView((ID3D12Resource*)sourceHost, &view, rtv);

            Span<byte> constants = stackalloc byte[256];
            constants.Clear();
            BinaryPrimitives.WriteSingleLittleEndian(constants, 1.0f / width);

            if (!CapturedBlockEncoderCompiler.ValidateParameters(constants[..16], width, width))
            {
                throw new InvalidOperationException("IRX combined fixture reciprocal refused.");
            }

            using var utility = AcquireUtilityContext(256, 2);
            MapPlanarColorUpload(utility.Upload, constants);
            var commands = (ID3D12GraphicsCommandList*)utility.List;
            var green = stackalloc float[4] { 0, 1, 0, 1 };
            TransitionHostResource(utility.List, sourceHost, 0, ColorPassTargetState, inputMip);
            commands->ClearRenderTargetView(rtv, green, 0, null);
            TransitionHostResource(utility.List, sourceHost, ColorPassTargetState, 0, inputMip);
            RecordCapturedBlockDispatch(utility.List, utility.Heap, utility.Upload, sourceHost, outputHost,
                inputMip, 0, groups, groups, encodeBc7, inputFormat: inputFormat);
            utility.SubmitAndWait(queue);
            CheckHostResult(_host->GetDeviceRemovedReason(), "IRX combined fixture encoder device status");

            if (encodeBc7)
            {
                PublishCompleteColorMip(queue, outputResource, 0);

                if (GetResourceWriterQueue(outputResource) != queue ||
                    !TryReadDecorationProducer(outputResource, 0, queue, out var diagnosticOutput) || diagnosticOutput)
                {
                    throw new InvalidOperationException("IRX BC7 single-mip writer publication failed.");
                }

                return;
            }

            MarkDecorationDiagnosticWrite(queue, outputResource, 0);

            if (GetResourceWriterQueue(outputResource) != 0 || GetColorSubresourceWriter(outputResource, 0) != 0 ||
                !TryReadDecorationProducer(outputResource, 0, queue, out var diagnostic) || !diagnostic)
            {
                throw new InvalidOperationException("IRX combined fixture standalone diagnostic ownership mismatch.");
            }

            for (var index = 0; index < expected.Length; index += 16)
            {
                var block = expected.Slice(index, 16);
                BinaryPrimitives.WriteUInt32LittleEndian(block, 0x0000FFFFU);
                BinaryPrimitives.WriteUInt32LittleEndian(block[4..], 0);
                BinaryPrimitives.WriteUInt32LittleEndian(block[8..], 0x07E007E0U);
                BinaryPrimitives.WriteUInt32LittleEndian(block[12..], 0);
            }
        }
        finally
        {
            ReleaseHostObject(rtvs);
            ReleaseHostObject(sourceHost);
        }
    }
}
