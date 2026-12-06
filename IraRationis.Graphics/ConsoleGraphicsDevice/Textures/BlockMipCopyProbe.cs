// /*
//  * @file BlockMipCopyProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\BlockMipCopyProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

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

        var source = RasterTexture(
            width: 64,
            height: 64,
            flags: 4);

        source.Format = 3;

        var destination = RasterTexture(
            width: 2048,
            height: 2048,
            flags: 0);

        destination.Format = 77;
        destination.MipLevels = 12;

        if (!BlockCopyPolicy.TryPlan(
                source: source,
                sourceSubresource: 0,
                destination: destination,
                destinationSubresource: 3,
                plan: out var plan)
            || plan.RowBytes != 1024
            || plan.Rows != 64
            || !plan.RequiresBridge
            || BlockCopyPolicy.TryPlan(
                source: source,
                sourceSubresource: 0,
                destination: destination,
                destinationSubresource: 2,
                plan: out var _)
            || BlockCopyPolicy.TryPlan(
                source: source,
                sourceSubresource: 1,
                destination: destination,
                destinationSubresource: 3,
                plan: out var _)
            || BlockCopyPolicy.TryPlan(
                source: source,
                sourceSubresource: 0,
                destination: destination,
                destinationSubresource: 12,
                plan: out var _))
        {
            throw new InvalidOperationException(message: "IRX block copy 64x64 UINT to 256x256 BC3 contract failed.");
        }

        source.Format = 17;
        destination.Format = 71;

        if (!BlockCopyPolicy.TryPlan(
                source: source,
                sourceSubresource: 0,
                destination: destination,
                destinationSubresource: 3,
                plan: out var bc1)
            || bc1.RowBytes != 512)
        {
            throw new InvalidOperationException(message: "IRX 64-bit BC1 block copy contract failed.");
        }

        destination.Format = 77;

        if (BlockCopyPolicy.TryPlan(
                source: source,
                sourceSubresource: 0,
                destination: destination,
                destinationSubresource: 3,
                plan: out var _))
        {
            throw new InvalidOperationException(message: "IRX block copy accepted unequal block sizes.");
        }

        source = RasterTexture(
            width: 1,
            height: 1,
            flags: 4);

        source.Format = 3;

        destination = RasterTexture(
            width: 4,
            height: 4,
            flags: 0);

        destination.Format = 98;
        destination.MipLevels = 3;

        if (!BlockCopyPolicy.TryPlan(
                source: source,
                sourceSubresource: 0,
                destination: destination,
                destinationSubresource: 2,
                plan: out var tail)
            || tail.RowBytes != 16
            || tail.Rows != 1
            || tail.DestinationWidth != 1
            || !tail.RequiresBridge)
        {
            throw new InvalidOperationException(message: "IRX block copy BC7 tail mip contract failed.");
        }

        destination.DepthOrArraySize = 2;

        if (!BlockCopyPolicy.TryPlan(
                source: source,
                sourceSubresource: 0,
                destination: destination,
                destinationSubresource: 5,
                plan: out var _)
            || BlockCopyPolicy.TryPlan(
                source: source,
                sourceSubresource: 0,
                destination: destination,
                destinationSubresource: 6,
                plan: out var _))
        {
            throw new InvalidOperationException(message: "IRX block copy array subresource bounds failed.");
        }

        var history = new GpuWriteRangeHistory(capacity: 2);

        if (!history.TryAdd(
                start: 100,
                bytes: 10)
            || !history.TryAdd(
                start: 120,
                bytes: 10)
            || history.TryAdd(
                start: 140,
                bytes: 10)
            || !history.TryAdd(
                start: 110,
                bytes: 10)
            || !history.TryAdd(
                start: 140,
                bytes: 10)
            || !history.TryAdd(
                start: 100,
                bytes: 30)
            || !history.Overlaps(
                start: 129,
                bytes: 1)
            || history.Overlaps(
                start: 130,
                bytes: 10)
            || !history.Overlaps(
                start: 140,
                bytes: 1)
            || history.TryAdd(
                start: ulong.MaxValue - 1,
                bytes: 2)
            || !history.Overlaps(
                start: ulong.MaxValue - 1,
                bytes: 2))
        {
            throw new InvalidOperationException(
                message: "IRX writable address history union or capacity contract failed.");
        }

        if (!history.TryGetOverlap(
                start: 129,
                bytes: 1,
                range: out var first)
            || first != (100UL, 130UL)
            || !history.TryGetOverlap(
                start: 135,
                bytes: 6,
                range: out var second)
            || second != (140UL, 150UL)
            || !history.TryGetOverlap(
                start: 105,
                bytes: 45,
                range: out var spanning)
            || spanning != first
            || history.TryGetOverlap(
                start: 130,
                bytes: 10,
                range: out var _)
            || history.TryGetOverlap(
                start: 150,
                bytes: 1,
                range: out var _)
            || history.TryGetOverlap(
                start: 0,
                bytes: 1,
                range: out var _)
            || history.TryGetOverlap(
                start: 100,
                bytes: 0,
                range: out var _)
            || history.TryGetOverlap(
                start: ulong.MaxValue - 1,
                bytes: 2,
                range: out var _)
            || !history.Overlaps(
                start: 0,
                bytes: 1))
        {
            throw new InvalidOperationException(
                message: "IRX writable address history diagnostic query contract failed.");
        }

        Console.WriteLine(value: "[graphics-probe] GPU-writable history overlap evidence contracts passed (CPU only).");

        Console.WriteLine(
            value: "[graphics-probe] IRX block copy shape, mip/slice and writable-range contracts passed (CPU only).");
    }

    private static void VerifyBlockMipCopyGpu(
        nint queue,
        nint allocator)
    {
        VerifyBlockCopyContracts();

        VerifyBlockMipCopyExtentGpu(
            queue: queue,
            allocator: allocator,
            baseWidth: 16,
            targetMip: 1);

        foreach (var mip in new uint[] { 1, 2, 3, 4, 5 })
        {
            VerifyBlockMipCopyExtentGpu(
                queue: queue,
                allocator: allocator,
                baseWidth: 32,
                targetMip: mip);
        }

        Console.WriteLine(
            value: "[graphics-probe] IRX-BC-COPY selected mip and BC3 tail GPU byte readback passed (6 fixtures).");

        if (EnableCapturedBlockEncoder && AllowDecorationDiagnostics)
        {
            VerifyBlockMipCopyExtentGpu(
                queue: queue,
                allocator: allocator,
                baseWidth: 2048,
                targetMip: 10,
                encode: true,
                destinationFormat: DXGI_FORMAT.DXGI_FORMAT_BC3_UNORM_SRGB);

            VerifyBlockMipCopyExtentGpu(
                queue: queue,
                allocator: allocator,
                baseWidth: 2048,
                targetMip: 11,
                encode: true,
                destinationFormat: DXGI_FORMAT.DXGI_FORMAT_BC3_UNORM_SRGB);

            Console.WriteLine(
                value:
                "[graphics-probe] IRX-BLOCK standalone encoder -> BC3 SRGB copy and diagnostic ownership passed (2 fixtures).");
        }

        if (BlockEncoderTranslations.ContainsKey(key: Bc7BlockEncoderCompiler.ContainerHash))
        {
            var capture = ReadBlockEncoderReplayFixture();

            VerifyBlockMipCopyExtentGpu(
                queue: queue,
                allocator: allocator,
                baseWidth: 32,
                targetMip: 3,
                encode: true,
                destinationFormat: DXGI_FORMAT.DXGI_FORMAT_BC7_UNORM_SRGB,
                capture: capture);

            VerifyBlockMipCopyExtentGpu(
                queue: queue,
                allocator: allocator,
                baseWidth: 32,
                targetMip: 5,
                encode: true,
                destinationFormat: DXGI_FORMAT.DXGI_FORMAT_BC7_UNORM_SRGB,
                capture: capture);

            foreach (var mip in new uint[] { 3, 10, 11 })
            {
                VerifyBlockMipCopyExtentGpu(
                    queue: queue,
                    allocator: allocator,
                    baseWidth: 2048,
                    targetMip: mip,
                    encode: true,
                    destinationFormat: DXGI_FORMAT.DXGI_FORMAT_BC7_UNORM,
                    capture: capture);
            }
        }
    }

    private static void VerifyBlockMipCopyExtentGpu(
        nint queue,
        nint allocator,
        uint baseWidth,
        uint targetMip,
        bool encode = false,
        DXGI_FORMAT destinationFormat = DXGI_FORMAT.DXGI_FORMAT_BC3_UNORM,
        (byte[] Shader, byte[] Root)? capture = null)
    {
        var encodeBc7 = encode
            && destinationFormat is DXGI_FORMAT.DXGI_FORMAT_BC7_UNORM
                or DXGI_FORMAT.DXGI_FORMAT_BC7_UNORM_SRGB;

        var inputFormat = destinationFormat == DXGI_FORMAT.DXGI_FORMAT_BC7_UNORM
            ? HostTextureViewFormats.Rgba8Unorm
            : HostTextureViewFormats.Rgba8Srgb;

        var width = Math.Max(
            val1: 1U,
            val2: baseWidth >> (int)targetMip);

        var blocks = (width + 3U) / 4U;
        var rowBytes = checked((int)blocks * 16);

        // Different packed words per block expose wrong row pitch or unintended conversion.
        var sourceDescription = RasterTexture(
            width: checked((int)blocks),
            height: checked((int)blocks),
            flags: 4);

        sourceDescription.Format = WideBlockOutputFormat;

        if (encode)
        {
            sourceDescription.Layout = 0x102;
            sourceDescription.Flags = 0x300004;
        }

        var destinationDescription = RasterTexture(
            width: checked((int)baseWidth),
            height: checked((int)baseWidth),
            flags: 0);

        destinationDescription.Format = (uint)destinationFormat;
        destinationDescription.MipLevels = checked((ushort)(targetMip + 1));
        nint source = 0, destination = 0, guestList = 0, readback = 0;

        try
        {
            source = CreateTransferProbeResource(description: sourceDescription);
            destination = CreateTransferProbeResource(description: destinationDescription);

            CheckHostResult(
                resultCode: MaterializeHostResource(
                    value: source,
                    host: out var sourceHost),
                operation: "IRX BC copy probe source");

            CheckHostResult(
                resultCode: MaterializeHostResource(
                    value: destination,
                    host: out var destinationHost),
                operation: "IRX BC copy probe destination");

            RequireHostObject(
                value: sourceHost,
                name: "IRX BC copy probe source");

            RequireHostObject(
                value: destinationHost,
                name: "IRX BC copy probe destination");

            var sourceFootprint = GetBlockCopyFootprint(
                texture: sourceHost,
                subresource: 0,
                expectedRows: blocks,
                expectedRowBytes: (uint)rowBytes,
                total: out var sourceBytes);

            var targetFootprint =
                GetBlockCopyFootprint(
                    texture: destinationHost,
                    subresource: targetMip,
                    expectedRows: blocks,
                    expectedRowBytes: (uint)rowBytes,
                    total: out var targetBytes);

            var expected = encodeBc7
                ? Array.Empty<byte>()
                : new byte[checked((int)blocks * rowBytes)];

            var listId = HostListId;
            var direct = (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT;

            CheckHostResult(
                resultCode: NewList(
                    nodes: 0,
                    kind: direct,
                    allocator: allocator,
                    pipeline: 0,
                    iid: &listId,
                    output: &guestList),
                operation: "IRX BC copy probe list");

            RequireHostObject(
                value: guestList,
                name: "IRX BC copy probe list");

            var dispatchData =
                stackalloc byte[BlockEncoderProbeTableBytes + CapturedBlockEncoderCompiler.ConstantBytes];

            if (capture is { } fixture)
            {
                RecordBlockEncoderReplay(
                    queue: queue,
                    list: guestList,
                    output: source,
                    baseWidth: baseWidth,
                    inputMip: targetMip,
                    inputFormat: inputFormat,
                    data: dispatchData,
                    fixture: fixture);

                if (GetResourceWriterQueue(resource: source) != 0)
                {
                    throw new InvalidOperationException(message: "IRX block encoder published before submission.");
                }
            }
            else if (encode)
            {
                VerifyAndProduceStandaloneEncodedBlocks(
                    queue: queue,
                    outputResource: source,
                    outputHost: sourceHost,
                    baseWidth: baseWidth,
                    inputMip: targetMip,
                    expected: expected,
                    encodeBc7: encodeBc7,
                    inputFormat: inputFormat);
            }
            else
            {
                for (var index = 0; index < expected.Length / 16; index++)
                {
                    var block = expected.AsSpan(
                        start: index * 16,
                        length: 16);

                    BinaryPrimitives.WriteUInt32LittleEndian(
                        destination: block,
                        value: 0x0000FFFFU - (uint)index * 0x0101U);

                    BinaryPrimitives.WriteUInt32LittleEndian(
                        destination: block[4..],
                        value: (uint)index * 0x01020304U);

                    BinaryPrimitives.WriteUInt32LittleEndian(
                        destination: block[8..],
                        value: 0x07E0F800U - (uint)index);

                    BinaryPrimitives.WriteUInt32LittleEndian(
                        destination: block[12..],
                        value: (uint)index * 0x11111111U);
                }

                var uploadBytes = new byte[checked((int)sourceBytes)];

                for (var row = 0; row < (int)blocks; row++)
                {
                    expected
                        .AsSpan(
                            start: row * rowBytes,
                            length: rowBytes)
                        .CopyTo(destination: uploadBytes.AsSpan(start: row * (int)sourceFootprint.Footprint.RowPitch));
                }

                using (var upload = AcquireUtilityContext(
                           uploadBytes: sourceBytes,
                           descriptorCount: 0))
                {
                    MapPlanarColorUpload(
                        host: upload.Upload,
                        snapshot: uploadBytes);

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

                    TransitionHostResource(
                        list: upload.List,
                        resource: sourceHost,
                        before: 0,
                        after: CopyDestination);

                    commands->CopyTextureRegion(
                        pDst: &to,
                        DstX: 0,
                        DstY: 0,
                        DstZ: 0,
                        pSrc: &from,
                        pSrcBox: null);

                    TransitionHostResource(
                        list: upload.List,
                        resource: sourceHost,
                        before: CopyDestination,
                        after: 0);

                    upload.SubmitAndWait(queue: queue);
                }

                MarkGpuWrite(
                    resource: source,
                    queue: queue);
            }

            var sourceLocation = new LinearCopyLocation { Resource = source, SubresourceIndex = 0 };
            var destinationLocation = new LinearCopyLocation { Resource = destination, SubresourceIndex = targetMip };
            var region = new LinearCopyBox { Right = blocks, Bottom = blocks, Back = 1 };

            delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, nint, nint, uint, void>
                copy = &CopyTextureGuestX;

            copy(
                guestList,
                (nint)(&destinationLocation),
                0,
                0,
                0,
                (nint)(&sourceLocation),
                (nint)(&region),
                0);

            if (GetColorSubresourceWriter(
                    value: destination,
                    subresource: targetMip)
                != 0)
            {
                throw new InvalidOperationException(message: "IRX block copy published before submission.");
            }

            delegate* unmanaged[Stdcall]<nint, int> close = &CloseList;

            CheckHostResult(
                resultCode: close(guestList),
                operation: "IRX BC copy probe close");

            SubmitWithCommandMemory(
                queue: queue,
                list: guestList,
                hostList: Host(value: guestList));

            if (capture.HasValue && GetResourceWriterQueue(resource: source) != queue)
            {
                throw new InvalidOperationException(
                    message: "IRX BC7 output was not published before its ordered copy.");
            }

            if (encode && !encodeBc7)
            {
                if (GetColorSubresourceWriter(
                        value: destination,
                        subresource: targetMip)
                    != 0
                    || GetResourceWriterQueue(resource: destination) != 0
                    || !TryReadDecorationProducer(
                        resource: destination,
                        subresource: targetMip,
                        queue: queue,
                        diagnostic: out var diagnostic)
                    || !diagnostic
                    || TryReadDecorationProducer(
                        resource: destination,
                        subresource: 0,
                        queue: queue,
                        diagnostic: out var _))
                {
                    throw new InvalidOperationException(
                        message: "IRX encoded copy lost diagnostic provenance or published unrelated mip ownership.");
                }
            }
            else if (GetColorSubresourceWriter(
                         value: destination,
                         subresource: targetMip)
                     != queue
                     || GetColorSubresourceWriter(
                         value: destination,
                         subresource: 0)
                     != 0
                     || GetResourceWriterQueue(resource: destination) != 0)
            {
                throw new InvalidOperationException(message: "IRX block copy published incorrect mip ownership.");
            }

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: targetBytes),
                    heapKind: 3,
                    state: CopyDestination,
                    output: &readback),
                operation: "IRX BC copy probe readback");

            RequireHostObject(
                value: readback,
                name: "IRX BC copy probe readback");

            using (var consumer = AcquireUtilityContext(
                       uploadBytes: 0,
                       descriptorCount: 0))
            {
                TransitionHostResource(
                    list: consumer.List,
                    resource: destinationHost,
                    before: 0,
                    after: CopySource,
                    subresource: targetMip);

                CopyEntityMaskProbePlane(
                    commands: (ID3D12GraphicsCommandList*)consumer.List,
                    resource: destinationHost,
                    plane: targetMip,
                    readback: readback,
                    footprint: targetFootprint);

                TransitionHostResource(
                    list: consumer.List,
                    resource: destinationHost,
                    before: CopySource,
                    after: 0,
                    subresource: targetMip);

                consumer.SubmitAndWait(queue: queue);

                CheckHostResult(
                    resultCode: _host->GetDeviceRemovedReason(),
                    operation: "IRX BC copy probe device status");
            }

            var nativeReadback = (ID3D12Resource*)readback;
            var range = new D3D12_RANGE { End = checked((nuint)targetBytes) };
            void* mapped = null;

            CheckHostResult(
                resultCode: nativeReadback->Map(
                    Subresource: 0,
                    pReadRange: &range,
                    ppData: &mapped),
                operation: "IRX BC copy readback map");

            try
            {
                if (mapped == null)
                {
                    throw new InvalidOperationException(message: "IRX BC copy null readback.");
                }

                for (var row = 0; row < (int)blocks; row++)
                {
                    var address = (byte*)mapped + row * (int)targetFootprint.Footprint.RowPitch;

                    if (encodeBc7)
                    {
                        for (var blockIndex = 0; blockIndex < (int)blocks; blockIndex++)
                        {
                            var words = new ReadOnlySpan<uint>(
                                pointer: (uint*)address + blockIndex * 4,
                                length: 4);

                            VerifyBc7Mode6Texels(
                                words: words,
                                mode: 0,
                                alphaRamp: false);
                        }
                    }
                    else if (!new ReadOnlySpan<byte>(
                                 pointer: address,
                                 length: rowBytes).SequenceEqual(
                                 other: expected.AsSpan(
                                     start: row * rowBytes,
                                     length: rowBytes)))
                    {
                        throw new InvalidOperationException(message: $"IRX BC copy packed bytes differ at row {row}.");
                    }
                }
            }
            finally
            {
                var written = default(D3D12_RANGE);

                nativeReadback->Unmap(
                    Subresource: 0,
                    pWrittenRange: &written);
            }

            Console.WriteLine(
                value:
                $"[graphics-probe] IRX-BC-COPY CopyTextureRegionX packed UINT -> {(encodeBc7 ? "BC7" : "BC3")} mip GPU readback passed; "
                + $"{blocks}x{blocks} -> {width}x{width}; mip={targetMip}; encoder={encode}; "
                + $"destinationFormat={destinationFormat}; guestDispatch={capture.HasValue}.");
        }
        finally
        {
            ReleaseHostObject(value: readback);
            ReleaseProbe(value: ref guestList);
            ReleaseProbe(value: ref destination);
            ReleaseProbe(value: ref source);
        }
    }

    private static void VerifyAndProduceStandaloneEncodedBlocks(
        nint queue,
        nint outputResource,
        nint outputHost,
        uint baseWidth,
        uint inputMip,
        Span<byte> expected,
        bool encodeBc7,
        uint inputFormat)
    {
        var width = Math.Max(
            val1: 1U,
            val2: baseWidth >> (int)inputMip);

        var blocks = (width + 3U) / 4U;
        var groups = (blocks + 7U) / 8U;

        var from = RasterTexture(
            width: checked((int)baseWidth),
            height: checked((int)baseWidth),
            flags: 1);

        from.Format = inputFormat;
        from.MipLevels = checked((ushort)(inputMip + 1));
        var to = ((ResourceObject*)outputResource)->Description;

        if (!TryGetCapturedBlockGeometry(
                source: from,
                inputMip: inputMip,
                destination: to,
                outputMip: 0,
                groupsX: groups,
                groupsY: groups,
                width: out var _,
                height: out var _,
                outputWidth: out var _,
                outputHeight: out var _,
                reason: out var reason,
                inputFormat: inputFormat))
        {
            throw new InvalidOperationException(message: $"IRX combined fixture admission refused: {reason}");
        }

        nint sourceHost = 0, rtvs = 0;

        try
        {
            CheckHostResult(
                resultCode: CreateHostResource(
                    description: from,
                    heapKind: 1,
                    state: 0,
                    output: &sourceHost),
                operation: "IRX combined fixture RGBA8 source");

            RequireHostObject(
                value: sourceHost,
                name: "IRX combined fixture RGBA8 source");

            rtvs = CreateEntityMaskProbeHeap(
                type: D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV,
                count: 1);

            var rtv = ((ID3D12DescriptorHeap*)rtvs)->GetCPUDescriptorHandleForHeapStart();

            var view = new D3D12_RENDER_TARGET_VIEW_DESC
            {
                Format = (DXGI_FORMAT)inputFormat,
                ViewDimension = D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2D
            };

            view.Anonymous.Texture2D.MipSlice = inputMip;

            _host->CreateRenderTargetView(
                pResource: (ID3D12Resource*)sourceHost,
                pDesc: &view,
                DestDescriptor: rtv);

            Span<byte> constants = stackalloc byte[256];
            constants.Clear();

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: constants,
                value: 1.0f / width);

            if (!CapturedBlockEncoderCompiler.ValidateParameters(
                    data: constants[..16],
                    width: width,
                    height: width))
            {
                throw new InvalidOperationException(message: "IRX combined fixture reciprocal refused.");
            }

            using var utility = AcquireUtilityContext(
                uploadBytes: 256,
                descriptorCount: 2);

            MapPlanarColorUpload(
                host: utility.Upload,
                snapshot: constants);

            var commands = (ID3D12GraphicsCommandList*)utility.List;
            var green = stackalloc float[4] { 0, 1, 0, 1 };

            TransitionHostResource(
                list: utility.List,
                resource: sourceHost,
                before: 0,
                after: ColorPassTargetState,
                subresource: inputMip);

            commands->ClearRenderTargetView(
                RenderTargetView: rtv,
                ColorRGBA: green,
                NumRects: 0,
                pRects: null);

            TransitionHostResource(
                list: utility.List,
                resource: sourceHost,
                before: ColorPassTargetState,
                after: 0,
                subresource: inputMip);

            RecordCapturedBlockDispatch(
                list: utility.List,
                heapValue: utility.Heap,
                upload: utility.Upload,
                input: sourceHost,
                output: outputHost,
                inputMip: inputMip,
                outputMip: 0,
                groupsX: groups,
                groupsY: groups,
                encodeBc7: encodeBc7,
                inputFormat: inputFormat);

            utility.SubmitAndWait(queue: queue);

            CheckHostResult(
                resultCode: _host->GetDeviceRemovedReason(),
                operation: "IRX combined fixture encoder device status");

            if (encodeBc7)
            {
                PublishCompleteColorMip(
                    queue: queue,
                    resource: outputResource,
                    mip: 0);

                if (GetResourceWriterQueue(resource: outputResource) != queue
                    || !TryReadDecorationProducer(
                        resource: outputResource,
                        subresource: 0,
                        queue: queue,
                        diagnostic: out var diagnosticOutput)
                    || diagnosticOutput)
                {
                    throw new InvalidOperationException(message: "IRX BC7 single-mip writer publication failed.");
                }

                return;
            }

            MarkDecorationDiagnosticWrite(
                queue: queue,
                resource: outputResource,
                subresource: 0);

            if (GetResourceWriterQueue(resource: outputResource) != 0
                || GetColorSubresourceWriter(
                    value: outputResource,
                    subresource: 0)
                != 0
                || !TryReadDecorationProducer(
                    resource: outputResource,
                    subresource: 0,
                    queue: queue,
                    diagnostic: out var diagnostic)
                || !diagnostic)
            {
                throw new InvalidOperationException(
                    message: "IRX combined fixture standalone diagnostic ownership mismatch.");
            }

            for (var index = 0; index < expected.Length; index += 16)
            {
                var block = expected.Slice(
                    start: index,
                    length: 16);

                BinaryPrimitives.WriteUInt32LittleEndian(
                    destination: block,
                    value: 0x0000FFFFU);

                BinaryPrimitives.WriteUInt32LittleEndian(
                    destination: block[4..],
                    value: 0);

                BinaryPrimitives.WriteUInt32LittleEndian(
                    destination: block[8..],
                    value: 0x07E007E0U);

                BinaryPrimitives.WriteUInt32LittleEndian(
                    destination: block[12..],
                    value: 0);
            }
        }
        finally
        {
            ReleaseHostObject(value: rtvs);
            ReleaseHostObject(value: sourceHost);
        }
    }
}
