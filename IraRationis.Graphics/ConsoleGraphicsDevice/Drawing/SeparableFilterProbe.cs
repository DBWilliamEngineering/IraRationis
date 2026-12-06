// /*
//  * @file SeparableFilterProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\SeparableFilterProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file SeparableFilterProbe.cs
 * @description Replays captured filter shaders with authored mip data and compares GPU pixels with a CPU reference.
 * @author Damon William
 * @date 2026-12-04
 * @details Exercises both axes, alpha weighting, bilinear edges, and mip-local publication on the real GPU.
 */

using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Raster.SeparableFilter;
using IraRationis.Shaders.Raster.SeparableFilter.Models;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int FilterProbeExtent = 4;

    private const uint FilterProbeMip = 1;

    private const uint FilterProbeTitleMip = 3;

    private const int FilterProbePixelBytes = 4;

    private const int FilterProbePitch = D3D12.D3D12_TEXTURE_DATA_PITCH_ALIGNMENT;

    private const int FilterProbeTransferBytes = FilterProbeExtent * FilterProbePitch;

    private const int FilterProbeTapCount = 2;

    private const float FilterProbeTapWeight = 0.25f;

    private const float FilterProbeOuterOffset = 1.5f;

    private const int FilterProbeTolerance = 2;

    private static void VerifySeparableFilterReplay(
        nint queue,
        nint allocator)
    {
        var directory = Environment.GetEnvironmentVariable(variable: "IRX_SEPARABLE_FILTER_FIXTURES");

        if (string.IsNullOrWhiteSpace(value: directory))
        {
            return;
        }

        var vertex = ReadFilterProbeStage(
            directory: directory,
            identity: "3E607B165AA5",
            stage: 1);

        var state = new List<PipelineStateRecord>();

        foreach (var path in Directory.EnumerateFiles(
                     path: directory,
                     searchPattern: "pso-*.bin"))
        {
            var parts = Path
                .GetFileNameWithoutExtension(path: path)
                .Split(separator: '-');

            if (parts.Length != 3
                || !uint.TryParse(
                    s: parts[1],
                    style: NumberStyles.None,
                    provider: CultureInfo.InvariantCulture,
                    result: out var kind)
                || state.Count >= 8
                || new FileInfo(fileName: path).Length > 512)
            {
                throw new InvalidDataException(message: "Filter probe PSO record is invalid.");
            }

            state.Add(
                item: new PipelineStateRecord(
                    Kind: kind,
                    Bytes: File.ReadAllBytes(path: path)));
        }

        // The captured shader inventory contains no decoded PSO records for these variants.
        // Use the already verified authored depthless state when the local fixture set has none.
        if (state.Count == 0)
        {
            state = CreateLightingLookupProbeState(format: FilterSrgb)
                .State;

            Console.WriteLine(
                value: "[graphics-probe] Filter replay uses authored depthless PSO state, not captured state.");
        }

        var rootBytes = ReadFilterProbeFile(
            directory: directory,
            pattern: "root-14619793F5B2*.bin",
            maximumBytes: MaximumRootSignatureBytes);

        nint root = 0;

        try
        {
            var id = RootSignatureId;
            delegate* unmanaged[Stdcall]<nint, uint, byte*, nuint, Guid*, nint*, int> createRoot = &CreateRootSignature;

            fixed (byte* bytes = rootBytes)
            {
                CheckHostResult(
                    resultCode: createRoot(
                        0,
                        0,
                        bytes,
                        (nuint)rootBytes.Length,
                        &id,
                        &root),
                    operation: "filter probe guest root");
            }

            RequireHostObject(
                value: root,
                name: "filter probe guest root");

            ReadOnlySpan<(string Pixel, bool Vertical, bool AlphaWeighted)> fixtures =
            [
                ("39D4F7E50FBA", false, true), ("5C3C242CFB21", true, true),
                ("E6FC56F4448F", false, false), ("7FE573CD95D1", true, false)
            ];

            foreach (var fixture in fixtures)
            {
                var stage = ReadFilterProbeStage(
                    directory: directory,
                    identity: fixture.Pixel,
                    stage: 2);

                VerifyFilterMipPixels(
                    queue: queue,
                    allocator: allocator,
                    root: root,
                    vertex: vertex,
                    pixel: stage,
                    stateRecords: state,
                    vertical: fixture.Vertical,
                    alphaWeighted: fixture.AlphaWeighted,
                    ordinary: false);

                VerifyFilterMipPixels(
                    queue: queue,
                    allocator: allocator,
                    root: root,
                    vertex: vertex,
                    pixel: stage,
                    stateRecords: state,
                    vertical: fixture.Vertical,
                    alphaWeighted: fixture.AlphaWeighted,
                    ordinary: true);

                if (fixture.AlphaWeighted)
                {
                    VerifyFilterMipPixels(
                        queue: queue,
                        allocator: allocator,
                        root: root,
                        vertex: vertex,
                        pixel: stage,
                        stateRecords: state,
                        vertical: fixture.Vertical,
                        alphaWeighted: fixture.AlphaWeighted,
                        ordinary: !fixture.Vertical,
                        mip: FilterProbeTitleMip);
                }
            }
        }
        finally
        {
            ReleaseProbe(value: ref root);
        }

        Console.WriteLine(
            value: "[graphics-probe] Separable filter mip-3 readback passed for both axes with mip-local publication.");

        Console.WriteLine(
            value:
            "[graphics-probe] Separable filter replay passed for four captured shaders, both SRV forms, offset views, empty count contracts, sRGB mip views, bilinear pixels, and alpha weighting.");
    }

    private static PipelineShader ReadFilterProbeStage(
        string directory,
        string identity,
        uint stage)
    {
        var bytes = ReadFilterProbeFile(
            directory: directory,
            pattern: identity + "*.cdxil",
            maximumBytes: SeparableFilterCompiler.MaximumContainerBytes);

        var hash = Convert.ToHexString(inArray: SHA256.HashData(source: bytes));

        if (!hash.StartsWith(
                value: identity,
                comparisonType: StringComparison.Ordinal))
        {
            throw new InvalidDataException(message: "Filter shader fixture identity differs.");
        }

        return new PipelineShader(
            Stage: stage,
            Hash: hash,
            Container: new ComputeShaderContainer(bytes: bytes));
    }

    private static byte[] ReadFilterProbeFile(
        string directory,
        string pattern,
        int maximumBytes)
    {
        var path = Directory
            .EnumerateFiles(
                path: directory,
                searchPattern: pattern)
            .Single();

        var file = new FileInfo(fileName: path);

        if (file.Length is <= 0 || file.Length > maximumBytes)
        {
            throw new InvalidDataException(message: $"Filter probe fixture has an invalid extent: {file.Name}");
        }

        return File.ReadAllBytes(path: path);
    }

    private static void VerifyFilterMipPixels(
        nint queue,
        nint allocator,
        nint root,
        PipelineShader vertex,
        PipelineShader pixel,
        List<PipelineStateRecord> stateRecords,
        bool vertical,
        bool alphaWeighted,
        bool ordinary,
        uint mip = FilterProbeMip)
    {
        const uint renderTargetFlag = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        const uint renderTargetHeapKind = (uint)D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
        const int srvWords = 10;
        const int rtvWords = 6;
        var baseExtent = FilterProbeExtent << (int)mip;

        var description = RasterTexture(
            width: baseExtent,
            height: baseExtent,
            flags: renderTargetFlag);

        description.Format = FilterSrgb;
        description.MipLevels = (ushort)(mip + 1);
        nint source = 0, destination = 0, list = 0, readback = 0, pipeline = 0, tapObject = 0;
        Span<byte> pixels = stackalloc byte[FilterProbeTransferBytes];
        pixels.Clear();

        for (var row = 0; row < FilterProbeExtent; row++)
        {
            for (var column = 0; column < FilterProbeExtent; column++)
            {
                var index = row * FilterProbePitch + column * FilterProbePixelBytes;
                pixels[index: index] = (byte)(45 + column * 37);
                pixels[index: index + 1] = (byte)(32 + row * 46);
                pixels[index: index + 2] = (byte)(38 + (row + column) * 19);
                pixels[index: index + 3] = (byte)(29 + (column + row * 2) * 21);
            }
        }

        try
        {
            var pipelineId = PipelineId;

            fixed (byte* vertexBytes = vertex.Container.Bytes)
            {
                fixed (byte* pixelBytes = pixel.Container.Bytes)
                {
                    ReadOnlySpan<ShaderBytecode> bytecode =
                    [
                        new() { Code = vertexBytes, Size = (nuint)vertex.Container.Bytes.Length },
                        new() { Code = pixelBytes, Size = (nuint)pixel.Container.Bytes.Length }
                    ];

                    CheckHostResult(
                        resultCode: StoreGraphicsPipeline(
                            root: root,
                            stages: bytecode,
                            kinds: [vertex.Stage, pixel.Stage],
                            records: stateRecords,
                            stream: true,
                            complete: true,
                            iid: &pipelineId,
                            output: &pipeline),
                        operation: "filter probe guest pipeline");
                }
            }

            RequireHostObject(
                value: pipeline,
                name: "filter probe guest pipeline");

            source = CreateTransferProbeResource(description: description);
            destination = CreateTransferProbeResource(description: description);
            var id = HostListId;

            CheckHostResult(
                resultCode: NewList(
                    nodes: 0,
                    kind: (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT,
                    allocator: allocator,
                    pipeline: 0,
                    iid: &id,
                    output: &list),
                operation: "filter probe command list");

            RequireHostObject(
                value: list,
                name: "filter probe command list");

            CheckHostResult(
                resultCode: MaterializeHostResource(
                    value: source,
                    host: out var sourceHost),
                operation: "filter probe source");

            RequireHostObject(
                value: sourceHost,
                name: "filter probe source");

            var footprint = new HostTextureTransferFootprint(
                Subresource: mip,
                Format: FilterUnorm,
                Width: FilterProbeExtent,
                Height: FilterProbeExtent,
                RowPitch: FilterProbePitch,
                Offset: 0);

            var stackDescriptors = stackalloc byte[128];
            var baseHandle = (ulong)(nuint)stackDescriptors;
            var imageHandle = baseHandle + DescriptorStride(kind: 0);
            var cbvHandle = imageHandle + DescriptorStride(kind: 0);

            var srv = new D3D12_SHADER_RESOURCE_VIEW_DESC
            {
                Format = (DXGI_FORMAT)FilterSrgb, Shader4ComponentMapping = DefaultFilterComponentMapping,
                ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D
            };

            srv.Anonymous.Texture2D = new D3D12_TEX2D_SRV { MostDetailedMip = mip, MipLevels = 1 };

            RecordDescriptor(
                kind: 18,
                heapKind: 0,
                handle: imageHandle,
                resource: source,
                counter: 0,
                description: (uint*)&srv,
                words: srvWords);

            var targetToken = stackalloc byte[(int)DescriptorStride(kind: renderTargetHeapKind)];
            var targetHandle = (ulong)(nuint)targetToken;
            var targetView = RenderTargetClearView.SingleTexture with { Mip = mip };
            var rtv = targetView.CreateHostView(format: FilterSrgb);

            RecordDescriptor(
                kind: ColorPassDescriptorKind,
                heapKind: renderTargetHeapKind,
                handle: targetHandle,
                resource: destination,
                counter: 0,
                description: (uint*)&rtv,
                words: rtvWords);

            var guestConstants = stackalloc uint[SeparableFilterProgram.MinimumGuestParameterBytes / sizeof(uint)];

            new Span<uint>(
                pointer: guestConstants,
                length: SeparableFilterProgram.MinimumGuestParameterBytes / sizeof(uint)).Clear();

            guestConstants[vertical
                ? 1
                : 0] = BitConverter.SingleToUInt32Bits(value: 1.0f / FilterProbeExtent);

            guestConstants[SeparableFilterProgram.GuestCountOffset / sizeof(uint)] = FilterProbeTapCount;
            var constantsAddress = (ulong)(nuint)guestConstants;

            var cbv = stackalloc uint[3]
            {
                (uint)constantsAddress, (uint)(constantsAddress >> 32),
                SeparableFilterProgram.MinimumGuestParameterBytes
            };

            delegate* unmanaged[Stdcall]<nint, uint*, ulong, void> createCbv = &CreateCbv;

            createCbv(
                0,
                cbv,
                cbvHandle);

            // A nonzero FirstElement must select the actual two taps, not the sentinel record.
            var taps = stackalloc float[]
                { 127, 127, 0, FilterProbeTapWeight, FilterProbeOuterOffset, FilterProbeTapWeight };

            var tapResource = HostBufferDescription(bytes: (FilterProbeTapCount + 1) * SeparableFilterProgram.TapBytes);
            var tapBytes = stackalloc byte[64];

            new Span<byte>(
                pointer: tapBytes,
                length: 64).Clear();

            var tapView = (D3D12_SHADER_RESOURCE_VIEW_DESC*)tapBytes;
            tapView->ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_BUFFER;
            tapView->Shader4ComponentMapping = DefaultFilterComponentMapping;
            tapView->Anonymous.Buffer.FirstElement = 1;
            tapView->Anonymous.Buffer.NumElements = FilterProbeTapCount;
            tapView->Anonymous.Buffer.StructureByteStride = SeparableFilterProgram.TapBytes;

            if (ordinary)
            {
                tapObject = CreateTransferProbeResource(description: tapResource);
                var storage = (ResourceObject*)tapObject;

                new ReadOnlySpan<float>(
                    pointer: taps,
                    length: 6).CopyTo(
                    destination: new Span<float>(
                        pointer: (void*)(nuint)storage->Address,
                        length: 6));

                RecordDescriptor(
                    kind: OrdinaryFilterSrvKind,
                    heapKind: 0,
                    handle: baseHandle,
                    resource: tapObject,
                    counter: 0,
                    description: (uint*)tapView,
                    words: srvWords);
            }
            else
            {
                *(ulong*)(tapBytes + PlacedViewAddressOffset) = (nuint)taps;
                delegate* unmanaged[Stdcall]<nint, uint*, uint*, ulong, void> createPlaced = &CreatePlacedSrv;

                createPlaced(
                    0,
                    (uint*)&tapResource,
                    (uint*)tapBytes,
                    baseHandle);
            }

            BindPipelineCore(
                self: list,
                pipeline: pipeline);

            BindRootCore(
                self: list,
                root: root,
                compute: false);

            BindTableCore(
                self: list,
                slot: 0,
                handle: baseHandle,
                compute: false);

            var command = StateFor(self: list);
            command.Topology = (uint)D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST;

            command.Viewports =
                [new D3D12_VIEWPORT { Width = FilterProbeExtent, Height = FilterProbeExtent, MaxDepth = 1 }];

            command.Scissors = [new RECT { right = FilterProbeExtent, bottom = FilterProbeExtent }];

            BindRenderTargetsCore(
                self: list,
                count: 1,
                handles: [targetHandle],
                contiguous: false,
                depth: null);

            delegate* unmanaged[Stdcall]<nint, uint, uint, uint, uint, void> dispatch = &DrawGuest;

            dispatch(
                list,
                3,
                1,
                0,
                0);

            if (command.MemoryBoundaries.Count != 1
                || command.MemoryBoundaries[index: 0].Copy?.SeparableFilter is not { } draw
                || draw.SourceMip != mip
                || draw.Target.Subresource != mip
                || GetColorSubresourceWriter(
                    value: destination,
                    subresource: mip)
                != 0
                || GetColorSubresourceWriter(
                    value: source,
                    subresource: mip)
                != 0)
            {
                throw new InvalidOperationException(message: "Filter did not record an ordered mip draw.");
            }

            Span<byte> invalidUpload = stackalloc byte[SeparableFilterProgram.HostUploadBytes];
            guestConstants[SeparableFilterProgram.GuestCountOffset / sizeof(uint)] = FilterProbeTapCount + 1;

            if (TryGatherFilterUpload(
                    draw: draw,
                    upload: invalidUpload,
                    count: out var _))
            {
                throw new InvalidOperationException(message: "Filter accepted a count beyond the placed tap view.");
            }

            // The native empty path reads only the signed count. Neither tap metadata
            // nor the positive-path LOD word is required to gather its upload.
            var savedToken = *(DescriptorToken*)stackDescriptors;
            *(DescriptorToken*)stackDescriptors = default(DescriptorToken);
            cbv[2] = FilterCountPrefix;

            createCbv(
                0,
                cbv,
                cbvHandle);

            guestConstants[SeparableFilterProgram.GuestCountOffset / sizeof(uint)] = 0;

            if (!TryGatherFilterUpload(
                    draw: draw,
                    upload: invalidUpload,
                    count: out var emptyCount,
                    reason: out var emptyFailure)
                || emptyCount != 0)
            {
                throw new InvalidOperationException(message: $"Filter empty-count contract failed: {emptyFailure}");
            }

            guestConstants[SeparableFilterProgram.GuestCountOffset / sizeof(uint)] = unchecked((uint)-1);

            if (!TryGatherFilterUpload(
                    draw: draw,
                    upload: invalidUpload,
                    count: out emptyCount)
                || emptyCount != 0)
            {
                throw new InvalidOperationException(message: "Filter signed negative count contract failed.");
            }

            guestConstants[SeparableFilterProgram.GuestCountOffset / sizeof(uint)] = FilterProbeTapCount;

            if (TryGatherFilterUpload(
                    draw: draw,
                    upload: invalidUpload,
                    count: out var _))
            {
                throw new InvalidOperationException(message: "Filter accepted a short positive-count CBV.");
            }

            *(DescriptorToken*)stackDescriptors = savedToken;
            cbv[2] = SeparableFilterProgram.MinimumGuestParameterBytes;

            createCbv(
                0,
                cbv,
                cbvHandle);

            WriteFilterProbeMip(
                queue: queue,
                source: source,
                host: sourceHost,
                pixels: pixels,
                footprint: footprint);

            delegate* unmanaged[Stdcall]<nint, int> close = &CloseList;

            CheckHostResult(
                resultCode: close(list),
                operation: "filter probe close");

            SubmitWithCommandMemory(
                queue: queue,
                list: list,
                hostList: Host(value: list));

            for (var candidateMip = 0U; candidateMip < description.MipLevels; candidateMip++)
            {
                var expectedWriter = candidateMip == mip
                    ? queue
                    : 0;

                if (GetColorSubresourceWriter(
                        value: source,
                        subresource: candidateMip)
                    != expectedWriter
                    || GetColorSubresourceWriter(
                        value: destination,
                        subresource: candidateMip)
                    != expectedWriter)
                {
                    throw new InvalidOperationException(
                        message: $"Filter mip {mip} published an unexpected writer for mip {candidateMip}.");
                }
            }

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: FilterProbeTransferBytes),
                    heapKind: (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK,
                    state: CopyDestination,
                    output: &readback),
                operation: "filter probe readback");

            RequireHostObject(
                value: readback,
                name: "filter probe readback");

            using var utility = AcquireUtilityContext(
                uploadBytes: 0,
                descriptorCount: 0);

            TransitionHostResource(
                list: utility.List,
                resource: draw.Target.Host,
                before: 0,
                after: CopySource,
                subresource: mip);

            RecordHostTextureTransfer(
                list: utility.List,
                texture: draw.Target.Host,
                buffer: readback,
                bufferBytes: FilterProbeTransferBytes,
                footprint: footprint,
                upload: false);

            TransitionHostResource(
                list: utility.List,
                resource: draw.Target.Host,
                before: CopySource,
                after: 0,
                subresource: mip);

            utility.SubmitAndWait(queue: queue);

            VerifyFilterReference(
                input: pixels,
                output: ReadRasterPixels(
                    readback: readback,
                    width: FilterProbeExtent,
                    height: FilterProbeExtent,
                    pitch: FilterProbePitch),
                vertical: vertical,
                alphaWeighted: alphaWeighted,
                mip: mip);
        }
        finally
        {
            ReleaseHostObject(value: readback);
            ReleaseProbe(value: ref list);
            ReleaseProbe(value: ref pipeline);
            ReleaseProbe(value: ref destination);
            ReleaseProbe(value: ref source);
            ReleaseProbe(value: ref tapObject);
        }
    }

    private static void WriteFilterProbeMip(
        nint queue,
        nint source,
        nint host,
        ReadOnlySpan<byte> pixels,
        HostTextureTransferFootprint footprint)
    {
        using var utility = AcquireUtilityContext(
            uploadBytes: FilterProbeTransferBytes,
            descriptorCount: 0);

        MapPlanarColorUpload(
            host: utility.Upload,
            snapshot: pixels);

        TransitionHostResource(
            list: utility.List,
            resource: host,
            before: 0,
            after: CopyDestination,
            subresource: footprint.Subresource);

        RecordHostTextureTransfer(
            list: utility.List,
            texture: host,
            buffer: utility.Upload,
            bufferBytes: FilterProbeTransferBytes,
            footprint: footprint,
            upload: true);

        TransitionHostResource(
            list: utility.List,
            resource: host,
            before: CopyDestination,
            after: 0,
            subresource: footprint.Subresource);

        utility.SubmitAndWait(queue: queue);

        PublishCompleteColorMip(
            queue: queue,
            resource: source,
            mip: footprint.Subresource);
    }

    private static void VerifyFilterReference(
        ReadOnlySpan<byte> input,
        ReadOnlySpan<byte> output,
        bool vertical,
        bool alphaWeighted,
        uint mip)
    {
        for (var row = 0; row < FilterProbeExtent; row++)
        {
            for (var column = 0; column < FilterProbeExtent; column++)
            {
                var center = ApplyFilterProbeAlpha(
                    color: ReadFilterProbePixel(
                        source: input,
                        column: column,
                        row: row),
                    alphaWeighted: alphaWeighted);

                var positive =
                    ReadFilterProbeSample(
                        source: input,
                        column: column,
                        row: row,
                        offset: FilterProbeOuterOffset,
                        vertical: vertical,
                        alphaWeighted: alphaWeighted);

                var negative =
                    ReadFilterProbeSample(
                        source: input,
                        column: column,
                        row: row,
                        offset: -FilterProbeOuterOffset,
                        vertical: vertical,
                        alphaWeighted: alphaWeighted);

                var sum = (center + center + positive + negative) * FilterProbeTapWeight;

                if (alphaWeighted)
                {
                    sum = new Vector4(
                        x: sum.X / sum.W,
                        y: sum.Y / sum.W,
                        z: sum.Z / sum.W,
                        w: sum.W);
                }
                else
                {
                    sum.W = 1;
                }

                var offset = (row * FilterProbeExtent + column) * FilterProbePixelBytes;

                for (var channel = 0; channel < FilterProbePixelBytes; channel++)
                {
                    var component = Math.Clamp(
                        value: sum[index: channel],
                        min: 0,
                        max: 1);

                    var encoded = channel == 3
                        ? component
                        : EncodeFilterProbeSrgb(value: component);

                    var expected = (int)MathF.Round(x: encoded * byte.MaxValue);

                    if (Math.Abs(value: output[index: offset + channel] - expected) > FilterProbeTolerance)
                    {
                        throw new InvalidOperationException(
                            message:
                            $"Filter mip {mip}, pixel ({column},{row}) channel {channel}: got {output[index: offset + channel]}, expected {expected}; vertical={vertical}, weighted={alphaWeighted}.");
                    }
                }
            }
        }
    }

    private static Vector4 ReadFilterProbeSample(
        ReadOnlySpan<byte> source,
        int column,
        int row,
        float offset,
        bool vertical,
        bool alphaWeighted)
    {
        var integer = (int)MathF.Floor(x: offset);
        var fraction = offset - integer;

        var sampleColumn = vertical
            ? column
            : column + integer;

        var sampleRow = vertical
            ? row + integer
            : row;

        var first = ReadFilterProbePixel(
            source: source,
            column: sampleColumn,
            row: sampleRow);

        var second = ReadFilterProbePixel(
            source: source,
            column: sampleColumn
            + (vertical
                ? 0
                : 1),
            row: sampleRow
            + (vertical
                ? 1
                : 0));

        return ApplyFilterProbeAlpha(
            color: Vector4.Lerp(
                value1: first,
                value2: second,
                amount: fraction),
            alphaWeighted: alphaWeighted);
    }

    private static Vector4 ApplyFilterProbeAlpha(
        Vector4 color,
        bool alphaWeighted)
    {
        return alphaWeighted
            ? new Vector4(
                x: color.X * color.W,
                y: color.Y * color.W,
                z: color.Z * color.W,
                w: color.W)
            : color;
    }

    private static Vector4 ReadFilterProbePixel(
        ReadOnlySpan<byte> source,
        int column,
        int row)
    {
        var index = Math.Clamp(
                value: row,
                min: 0,
                max: FilterProbeExtent - 1)
            * FilterProbePitch
            + Math.Clamp(
                value: column,
                min: 0,
                max: FilterProbeExtent - 1)
            * FilterProbePixelBytes;

        var alpha = source[index: index + 3] / (float)byte.MaxValue;

        return new Vector4(
            x: DecodeFilterProbeSrgb(encoded: source[index: index]),
            y: DecodeFilterProbeSrgb(encoded: source[index: index + 1]),
            z: DecodeFilterProbeSrgb(encoded: source[index: index + 2]),
            w: alpha);
    }

    private static float DecodeFilterProbeSrgb(
        byte encoded)
    {
        var value = encoded / (float)byte.MaxValue;

        return value <= 0.04045f
            ? value / 12.92f
            : MathF.Pow(
                x: (value + 0.055f) / 1.055f,
                y: 2.4f);
    }

    private static float EncodeFilterProbeSrgb(
        float value)
    {
        return value <= 0.0031308f
            ? value * 12.92f
            : 1.055f
            * MathF.Pow(
                x: value,
                y: 1.0f / 2.4f)
            - 0.055f;
    }
}
