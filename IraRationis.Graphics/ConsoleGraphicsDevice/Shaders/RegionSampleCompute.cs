// /*
//  * @file RegionSampleCompute.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\RegionSampleCompute.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file RegionSampleCompute.cs
 * @description Executes the verified HDR rectangle sampler with ordered region ownership.
 * @author Damon William
 * @date 2026-12-03
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Numerics;
using System.Security.Cryptography;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Compute;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const uint RegionInputFormat = (uint)DXGI_FORMAT.DXGI_FORMAT_BC6H_UF16;

    private const uint RegionOutputFormat = (uint)DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT;

    private const uint RegionDefaultMapping = 5768;

    private const uint RegionUavKind = 19;

    private const uint RegionPlacedSrvKind = 70;

    private const int MaximumPendingRegionImages = 64;

    private static readonly Lazy<(nint Root, nint Pipeline)> RegionSamplePipeline = new(
        valueFactory: static () =>
            CreateRegionPipeline(operation: RegionSampleCompiler.Operation.Filtered));
    private static readonly Lazy<(nint Root, nint Pipeline)> RegionLoadPipeline = new(
        valueFactory: static () =>
            CreateRegionPipeline(operation: RegionSampleCompiler.Operation.Load));
    private static readonly Lazy<(nint Root, nint Pipeline)> RegionFlipLoadPipeline = new(
        valueFactory: static () =>
            CreateRegionPipeline(operation: RegionSampleCompiler.Operation.LoadFlipY));

    // All accesses use TextureSubresourceWriterGate. A partial image has no normal writer.
    private static readonly Dictionary<(nint Resource, long Generation), PendingRegionImage>
        PendingRegionImages = new();

    private static (nint Root, nint Pipeline) CreateRegionPipeline(
        RegionSampleCompiler.Operation operation)
    {
        var access = operation == RegionSampleCompiler.Operation.Filtered
            ? D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_SAMPLE
            : D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_LOAD;

        if (!SupportsHostTextureAccess(
                format: RegionInputFormat,
                requiredSupport: access))
        {
            throw new NotSupportedException(
                message: $"region sampler requires {access} for format={RegionInputFormat}");
        }

        return CreateImageComputePipeline(
            shaderSource: RegionSampleCompiler.GetHostSource(operation: operation),
            outputFormat: RegionOutputFormat);
    }

    private static (nint Root, nint Pipeline) GetRegionPipeline(
        RegionSampleCompiler.Operation operation)
    {
        return operation switch
        {
            RegionSampleCompiler.Operation.Filtered => RegionSamplePipeline.Value,
            RegionSampleCompiler.Operation.Load => RegionLoadPipeline.Value,
            RegionSampleCompiler.Operation.LoadFlipY => RegionFlipLoadPipeline.Value,
            var _ => throw new ArgumentOutOfRangeException(paramName: nameof(operation))
        };
    }

    private static bool RejectRegionSample(
        string reason)
    {
        Console.Error.WriteLine(value: $"[graphics] IRX-REGION-SAMPLE refused: {reason}.");

        return false;
    }

    private static bool TryRecordRegionSample(
        nint self,
        RecordedCommandState state,
        ComputePipelineState metadata,
        uint x,
        uint y,
        uint z,
        uint flags)
    {
        if (_host == null
            || Host(value: self) == 0
            || !CanExecuteDirectCompute(list: self)
            || flags != 0
            || z != 1
            || x is 0 or > 128
            || y is 0 or > 128
            || state.Compute.Signature != metadata.Root
            || !IsRootSignature(value: metadata.Root)
            || state.Compute.Tables.Count != 1
            || !state.Compute.Tables.TryGetValue(
                key: 0,
                value: out var table)
            || table == 0
            || table > (ulong)nint.MaxValue - 96
            || state.Compute.Constants.Count != 0
            || state.Compute.Views.Count != 0
            || state.MemoryBoundaries.Count >= MaximumMemoryOperations)
        {
            return RejectRegionSample(reason: "dispatch/root table contract");
        }

        var classification = Volatile.Read(location: ref metadata.Shader.RegionSampleClassification);

        if (classification == 0)
        {
            classification = RegionSampleCompiler.TryClassify(
                container: metadata.Shader.Bytes,
                operation: out var classified)
                ? (int)classified
                : -1;

            Interlocked.CompareExchange(
                location1: ref metadata.Shader.RegionSampleClassification,
                value: classification,
                comparand: 0);
        }

        if (Convert.ToHexString(inArray: SHA256.HashData(source: RootSignatureBlob(value: metadata.Root)))
            != RegionSampleCompiler.RootHash
            || classification <= 0)
        {
            return RejectRegionSample(reason: "shader/root identity");
        }

        var operation = (RegionSampleCompiler.Operation)classification;

        if (!TryGetTextureSource(
                state: state,
                handle: table + RegionSampleCompiler.SourceOffset,
                source: out var input)
            || input is not { Kind: RegionPlacedSrvKind, Description: { Length: 40 } srv }
            || !TryGetTextureView(
                source: input,
                viewFormat: out var format)
            || format != RegionInputFormat
            || ReadDescriptorUInt32(
                bytes: srv,
                offset: 8)
            != RegionDefaultMapping
            || ReadDescriptorUInt32(
                bytes: srv,
                offset: 16)
            != 0
            || ReadDescriptorUInt32(
                bytes: srv,
                offset: 20)
            != 1
            || ReadDescriptorUInt32(
                bytes: srv,
                offset: 24)
            != 0
            || ReadDescriptorUInt32(
                bytes: srv,
                offset: 28)
            != 0)
        {
            return RejectRegionSample(reason: "t71 placed BC6H single-mip view");
        }

        var outputHandle = table + RegionSampleCompiler.DestinationOffset;

        if (!TryReadMappingRecord(
                address: outputHandle,
                result: out DescriptorToken token)
            || token.Tag != DescriptorTag
            || token.Kind != RegionUavKind)
        {
            return RejectRegionSample(reason: "u6 token");
        }

        DescriptorMetadata? record;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(
                key: token.Id,
                value: out record);
        }

        if (record is not { Kind: RegionUavKind, Description: { Length: 40 } uav }
            || record.Counter != 0
            || !IsResource(value: record.Resource)
            || record.Resource == input.Resource
            || ReadDescriptorUInt32(
                bytes: uav,
                offset: 0)
            != RegionOutputFormat
            || ReadDescriptorUInt32(
                bytes: uav,
                offset: 4)
            != 4
            || ReadDescriptorUInt32(
                bytes: uav,
                offset: 8)
            != 0
            || ReadDescriptorUInt32(
                bytes: uav,
                offset: 12)
            != 0
            || !TryReadConstantDescriptor(
                address: table + RegionSampleCompiler.ConstantsOffset,
                minimum: RegionSampleCompiler.ConstantBytes,
                descriptor: out var constants)
            || constants.Size != RegionSampleCompiler.ConstantBytes)
        {
            return RejectRegionSample(reason: "u6 RGBA16_FLOAT view or b5 constants");
        }

        var source = (ResourceObject*)input.Resource;
        var destination = (ResourceObject*)record.Resource;
        var from = source->Description;
        var to = destination->Description;

        if (source->Generation != input.Generation
            || destination->Generation != record.ResourceGeneration
            || from.Format != RegionInputFormat
            || from.MipLevels != 1
            || from.Layout != 0x105
            || (from.Flags & 7U) != 0
            || to.Dimension != 3
            || to.Format != RegionOutputFormat
            || to.DepthOrArraySize != 1
            || to.MipLevels != 1
            || to.SampleCount != 1
            || to.SampleQuality != 0
            || to.Layout != 0x102
            || (to.Flags & 6U) != 4U
            || to.Width is 0 or > RegionSampleCompiler.MaximumExtent
            || to.Height is 0 or > RegionSampleCompiler.MaximumExtent
            || source->Address == 0
            || destination->Address == 0
            || !ResourceFootprint(
                description: from,
                info: out var fromFootprint)
            || !ResourceFootprint(
                description: to,
                info: out var toFootprint)
            || fromFootprint.Size == 0
            || toFootprint.Size == 0
            || fromFootprint.Size > ulong.MaxValue - source->Address
            || toFootprint.Size > ulong.MaxValue - destination->Address
            || (source->Address < destination->Address + toFootprint.Size
                && destination->Address < source->Address + fromFootprint.Size))
        {
            return RejectRegionSample(reason: "resource shape, generation or virtual overlap");
        }

        if (!TryProveTextureTransferBacking(
                source: source,
                destination: destination,
                proof: out var proof,
                reason: out var reason,
                allowPrivateDestination: true))
        {
            return RejectRegionSample(reason: $"physical backing: {reason}");
        }

        TraceGraphicsSuccess(
            message: $"[graphics] IRX-REGION-SAMPLE backing admission: {reason}; "
            + $"operation={operation}; inputGeneration={source->Generation}; "
            + $"inputDescriptor={input.Token}; inputAddress=0x{source->Address:X}; "
            + $"inputExtent={from.Width}x{from.Height}; generation={destination->Generation}; "
            + $"address=0x{destination->Address:X}.");

        _ = GetRegionPipeline(operation: operation);

        var output = new TextureSource(
            Handle: outputHandle,
            Token: token.Id,
            Kind: token.Kind,
            Resource: record.Resource,
            Generation: record.ResourceGeneration,
            Description: record.Description);

        state.RetainObject(value: input.Resource);
        state.RetainObject(value: output.Resource);

        var boundary = new RegionSampleBoundary(
            Input: input,
            Output: output,
            ConstantHandle: table + RegionSampleCompiler.ConstantsOffset,
            GroupsX: x,
            GroupsY: y,
            InputAddress: source->Address,
            OutputAddress: destination->Address,
            Backing: proof,
            Operation: operation);

        SealMemoryBoundary(
            self: self,
            state: state,
            write: null,
            wait: null,
            copy: new DeferredCopy(
                Destination: 0,
                Source: 0,
                Size: 0,
                RegionSample: boundary));

        return true;
    }

    private static void ExecuteRegionSample(
        nint queue,
        RegionSampleBoundary boundary)
    {
        if (queue == 0
            || !IsTextureSourceCurrent(source: boundary.Input)
            || !IsTextureSourceCurrent(source: boundary.Output))
        {
            throw new InvalidOperationException(message: "region sample stale bindings");
        }

        var source = (ResourceObject*)boundary.Input.Resource;
        var destination = (ResourceObject*)boundary.Output.Resource;

        var currentBacking = boundary.Backing;

        if (source->Address != boundary.InputAddress || destination->Address != boundary.OutputAddress)
        {
            throw new InvalidOperationException(message: "region sample addresses changed");
        }

        if (currentBacking is { } proof)
        {
            if (!TryRefreshTextureTransferBacking(
                    source: source,
                    destination: destination,
                    proof: proof,
                    current: out var refreshed))
            {
                throw new InvalidOperationException(
                    message: "region sample backing unavailable or changed at ordered submission");
            }

            currentBacking = refreshed;
        }
        else if (!HasOwnedTextureBacking(resource: source) || !HasOwnedTextureBacking(resource: destination))
        {
            throw new InvalidOperationException(message: "region sample backing ownership lost");
        }

        Span<byte> upload = stackalloc byte[256];
        upload.Clear();
        var bytes = upload[..RegionSampleCompiler.ConstantBytes];

        if (!TryReadConstantDescriptor(
                address: boundary.ConstantHandle,
                minimum: bytes.Length,
                descriptor: out var cbv)
            || cbv.Size != bytes.Length
            || !TryReadGuestMemory(
                address: cbv.Address,
                destination: bytes)
            || !TryReadConstantDescriptor(
                address: boundary.ConstantHandle,
                minimum: bytes.Length,
                descriptor: out var after)
            || !MatchesConstantDescriptor(
                leftDescriptor: cbv,
                rightDescriptor: after)
            || !RegionSampleCompiler.TryReadRegion(
                bytes: bytes,
                destinationWidth: checked((uint)destination->Description.Width),
                destinationHeight: destination->Description.Height,
                groupsX: boundary.GroupsX,
                groupsY: boundary.GroupsY,
                operation: boundary.Operation,
                sourceWidth: checked((uint)source->Description.Width),
                sourceHeight: source->Description.Height,
                region: out var region))
        {
            throw new InvalidOperationException(
                message: $"region sample b5 bounds/transform refused; bytes={Convert.ToHexString(bytes: bytes)}");
        }

        CheckHostResult(
            resultCode: MaterializeHostResource(
                value: boundary.Input.Resource,
                host: out var inputHost),
            operation: "region sample source");

        CheckHostResult(
            resultCode: MaterializeHostResource(
                value: boundary.Output.Resource,
                host: out var outputHost),
            operation: "region sample destination");

        RequireHostObject(
            value: inputHost,
            name: "region sample source");

        RequireHostObject(
            value: outputHost,
            name: "region sample destination");

        if (inputHost == outputHost)
        {
            throw new InvalidOperationException(message: "region sample host alias");
        }

        var binding = new PlanarColorTextureBinding(
            Source: boundary.Input,
            Host: inputHost);

        if (!TryPrepareOrderedSampledTextureSource(
                queue: queue,
                binding: binding,
                reason: out var sourceReason,
                expectedBacking: currentBacking?.SourceRuns
                ?? default(ImmutableArray<(ulong SectionId, ulong ByteOffset, ulong ByteLength)>)))
        {
            Console.Error.WriteLine(
                value: $"[graphics] DGTE SOURCE AUTHORITY: operation={boundary.Operation}; "
                + $"descriptor={boundary.Input.Token}; generation={boundary.Input.Generation}; "
                + $"address=0x{source->Address:X}; format={source->Description.Format}; "
                + $"layout=0x{source->Description.Layout:X}; flags=0x{source->Description.Flags:X}; "
                + $"extent={source->Description.Width}x{source->Description.Height}; "
                + $"queue=0x{queue:X}; outputGeneration={boundary.Output.Generation}; "
                + $"outputAddress=0x{destination->Address:X}; "
                + $"groups={boundary.GroupsX}x{boundary.GroupsY}; "
                + $"reason={sourceReason}.");

            ReportTextureBackingFailure(
                queue: queue,
                textures: [binding]);

            if (TryOmitUnavailableProducer(
                    family: "RegionSample",
                    reason: sourceReason))
            {
                return;
            }

            throw new InvalidOperationException(message: $"region sample source authority refused: {sourceReason}");
        }

        var key = (boundary.Output.Resource, boundary.Output.Generation);
        PendingRegionImage? pending;

        lock (TextureSubresourceWriterGate)
        {
            if (PendingRegionImages.TryGetValue(
                    key: key,
                    value: out pending))
            {
                if (pending.Host != outputHost
                    || pending.Queue != queue
                    || !MatchesRegionDestinationProof(
                        previous: pending.Backing,
                        current: currentBacking))
                {
                    throw new InvalidOperationException(
                        message: "region sample partial image host, queue or backing changed");
                }
            }
            else
            {
                if (!CheckDecorationDestination(
                        resource: boundary.Output.Resource,
                        subresource: 0,
                        queue: queue,
                        diagnostic: out var _))
                {
                    throw new InvalidOperationException(message: "region sample destination writer conflict");
                }

                // Existing full content permits a partial overwrite; otherwise collect exact coverage.
                if (!TryReadDecorationProducer(
                        resource: boundary.Output.Resource,
                        subresource: 0,
                        queue: queue,
                        diagnostic: out var _))
                {
                    if (PendingRegionImages.Count >= MaximumPendingRegionImages)
                    {
                        throw new InvalidOperationException(message: "region sample pending image budget exhausted");
                    }

                    pending = new PendingRegionImage(
                        host: outputHost,
                        queue: queue,
                        width: checked((uint)destination->Description.Width),
                        height: destination->Description.Height,
                        backing: currentBacking);

                    PendingRegionImages.Add(
                        key: key,
                        value: pending);
                }
            }
        }

        if (!IsTextureSourceCurrent(source: boundary.Input)
            || !IsTextureSourceCurrent(source: boundary.Output)
            || (currentBacking is { } finalProof
                && !IsTextureTransferBackingCurrent(
                    source: source,
                    destination: destination,
                    proof: finalProof)))
        {
            throw new InvalidOperationException(
                message: "region sample backing or bindings changed during source preparation");
        }

        using var utility = AcquireUtilityContext(
            uploadBytes: 256,
            descriptorCount: 2);

        MapPlanarColorUpload(
            host: utility.Upload,
            snapshot: upload);

        RecordRegionSampleDispatch(
            list: utility.List,
            heapValue: utility.Heap,
            upload: utility.Upload,
            input: inputHost,
            output: outputHost,
            x: boundary.GroupsX,
            y: boundary.GroupsY,
            operation: boundary.Operation);

        utility.SubmitAndWait(queue: queue);

        CheckHostResult(
            resultCode: _host->GetDeviceRemovedReason(),
            operation: "region sample device status");

        if (!IsTextureSourceCurrent(source: boundary.Input)
            || !IsTextureSourceCurrent(source: boundary.Output)
            || (currentBacking is { } completedProof
                && !IsTextureTransferBackingCurrent(
                    source: source,
                    destination: destination,
                    proof: completedProof)))
        {
            throw new InvalidOperationException(message: "region sample backing changed before completion publication");
        }

        lock (TextureSubresourceWriterGate)
        {
            if (pending != null
                && (!PendingRegionImages.TryGetValue(
                        key: key,
                        value: out var current)
                    || !ReferenceEquals(
                        objA: current,
                        objB: pending)))
            {
                throw new InvalidOperationException(
                    message: "region sample destination ownership changed during submission");
            }

            var complete = pending == null || pending.Add(region: region);

            if (complete)
            {
                _ = PendingRegionImages.Remove(key: key);

                // Semantic lowering is not yet differential-validated against guest HDR samples.
                // Do not promote candidate results to authoritative color content.
                MarkDecorationDiagnosticWrite(
                    queue: queue,
                    resource: boundary.Output.Resource,
                    subresource: 0);
            }

            var observations = Interlocked.Increment(location: ref _colorRegionCompletions);

            if (!AllowIncompleteOperations
                || TraceEveryGraphicsRefusal
                || observations <= 4
                || (observations & (observations - 1)) == 0)
            {
                Console.Error.WriteLine(
                    value:
                    $"[graphics] IRX-REGION-SAMPLE GPU COMPLETED operation={boundary.Operation}; generation={destination->Generation}; queue=0x{queue:X}; "
                    + $"rect={region.X},{region.Y},{region.Width},{region.Height}; completeCoverage={complete}; diagnostic=True; b5={Convert.ToHexString(bytes: bytes)}; observations={observations}.");
            }
        }

        Interlocked.Increment(location: ref _dispatches);
    }

    private static void RecordRegionSampleDispatch(
        nint list,
        nint heapValue,
        nint upload,
        nint input,
        nint output,
        uint x,
        uint y,
        RegionSampleCompiler.Operation operation)
    {
        const uint shaderRead = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
        const uint unordered = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
        var pipeline = GetRegionPipeline(operation: operation);
        var heap = (ID3D12DescriptorHeap*)heapValue;
        var cpu = heap->GetCPUDescriptorHandleForHeapStart();

        var srv = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = (DXGI_FORMAT)RegionInputFormat, ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
            Shader4ComponentMapping = RegionDefaultMapping
        };

        srv.Anonymous.Texture2D.MipLevels = 1;

        _host->CreateShaderResourceView(
            pResource: (ID3D12Resource*)input,
            pDesc: &srv,
            DestDescriptor: cpu);

        cpu.ptr += _host->GetDescriptorHandleIncrementSize(DescriptorHeapType: 0);

        var uav = new D3D12_UNORDERED_ACCESS_VIEW_DESC
        {
            Format = (DXGI_FORMAT)RegionOutputFormat, ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D
        };

        _host->CreateUnorderedAccessView(
            pResource: (ID3D12Resource*)output,
            pCounterResource: null,
            pDesc: &uav,
            DestDescriptor: cpu);

        TransitionHostResource(
            list: list,
            resource: input,
            before: 0,
            after: shaderRead,
            subresource: 0);

        TransitionHostResource(
            list: list,
            resource: output,
            before: 0,
            after: unordered,
            subresource: 0);

        var commands = (ID3D12GraphicsCommandList*)list;

        commands->SetDescriptorHeaps(
            NumDescriptorHeaps: 1,
            ppDescriptorHeaps: &heap);

        commands->SetComputeRootSignature(pRootSignature: (ID3D12RootSignature*)pipeline.Root);
        commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)pipeline.Pipeline);

        commands->SetComputeRootConstantBufferView(
            RootParameterIndex: 0,
            BufferLocation: ((ID3D12Resource*)upload)->GetGPUVirtualAddress());

        commands->SetComputeRootDescriptorTable(
            RootParameterIndex: 1,
            BaseDescriptor: heap->GetGPUDescriptorHandleForHeapStart());

        commands->Dispatch(
            ThreadGroupCountX: x,
            ThreadGroupCountY: y,
            ThreadGroupCountZ: 1);

        TransitionHostResource(
            list: list,
            resource: output,
            before: unordered,
            after: 0,
            subresource: 0);

        TransitionHostResource(
            list: list,
            resource: input,
            before: shaderRead,
            after: 0,
            subresource: 0);
    }

    private static void VerifyRegionSampleContracts(
        nint queue)
    {
        Span<byte> bytes = stackalloc byte[RegionSampleCompiler.ConstantBytes];
        bytes.Clear();

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes,
            value: 128);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes[4..],
            value: 128);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: bytes[32..],
            value: 1f / 128);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: bytes[36..],
            value: 1f / 128);

        var pending = new PendingRegionImage(
            host: 0,
            queue: 0,
            width: 384,
            height: 384);

        for (var row = 0U; row < 3; row++)
        {
            for (var col = 0U; col < 3; col++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(
                    destination: bytes[16..],
                    value: col * 128);

                BinaryPrimitives.WriteUInt32LittleEndian(
                    destination: bytes[20..],
                    value: row * 128);

                if (!RegionSampleCompiler.TryReadRegion(
                        bytes: bytes,
                        destinationWidth: 384,
                        destinationHeight: 384,
                        groupsX: 16,
                        groupsY: 16,
                        region: out var region)
                    || pending.Add(region: region) != (row == 2 && col == 2)
                    || pending.Add(region: region) != (row == 2 && col == 2))
                {
                    throw new InvalidOperationException(message: "region sample coverage failed");
                }
            }
        }

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes[16..],
            value: 0);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes[20..],
            value: 0);

        if (!RegionSampleCompiler.TryReadRegion(
                bytes: bytes,
                destinationWidth: 384,
                destinationHeight: 384,
                groupsX: 8,
                groupsY: 32,
                region: out var clipped)
            || clipped.Width != 64
            || clipped.Height != 128)
        {
            throw new InvalidOperationException(
                message: "region sample dispatched coverage differs from actual clipped lanes");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes[16..],
            value: 257);

        if (RegionSampleCompiler.TryReadRegion(
                bytes: bytes,
                destinationWidth: 384,
                destinationHeight: 384,
                groupsX: 16,
                groupsY: 16,
                region: out var _))
        {
            throw new InvalidOperationException(message: "out of bounds region admitted");
        }

        VerifyRegionLoadParameters();

        VerifyRegionSampleGpu(
            queue: queue,
            operation: RegionSampleCompiler.Operation.Filtered);

        VerifyRegionSampleGpu(
            queue: queue,
            operation: RegionSampleCompiler.Operation.Load);

        VerifyRegionSampleGpu(
            queue: queue,
            operation: RegionSampleCompiler.Operation.LoadFlipY);

        Console.WriteLine(
            value:
            "[graphics-probe] Region sample and both BC6H integer load variants passed GPU readback (no guest differential validation).");
    }

    private static void VerifyRegionLoadParameters()
    {
        Span<byte> bytes = stackalloc byte[RegionSampleCompiler.ConstantBytes];
        bytes.Clear();

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes,
            value: 128);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes[4..],
            value: 128);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes[8..],
            value: 1);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes[16..],
            value: 128);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes[20..],
            value: 256);

        // Unused transform data must not affect integer loads.
        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes[32..],
            value: 0x7FC00000);

        foreach (var operation in new[]
                     { RegionSampleCompiler.Operation.Load, RegionSampleCompiler.Operation.LoadFlipY })
        {
            if (!RegionSampleCompiler.TryReadRegion(
                    bytes: bytes,
                    destinationWidth: 384,
                    destinationHeight: 384,
                    groupsX: 8,
                    groupsY: 16,
                    operation: operation,
                    sourceWidth: 128,
                    sourceHeight: 128,
                    region: out var region)
                || region
                != new RegionSampleCompiler.Region(
                    X: 128,
                    Y: 256,
                    Width: 64,
                    Height: 128)
                || RegionSampleCompiler.TryReadRegion(
                    bytes: bytes,
                    destinationWidth: 384,
                    destinationHeight: 384,
                    groupsX: 8,
                    groupsY: 16,
                    operation: operation,
                    sourceWidth: 128,
                    sourceHeight: 127,
                    region: out var _))
            {
                throw new InvalidOperationException(message: "region integer load bounds or clipped coverage failed");
            }

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: bytes[12..],
                value: 1);

            if (RegionSampleCompiler.TryReadRegion(
                    bytes: bytes,
                    destinationWidth: 384,
                    destinationHeight: 384,
                    groupsX: 16,
                    groupsY: 16,
                    operation: operation,
                    sourceWidth: 128,
                    sourceHeight: 128,
                    region: out var _))
            {
                throw new InvalidOperationException(message: "region integer load admitted an unexposed mip");
            }

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: bytes[12..],
                value: 0);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: bytes[8..],
                value: 0);

            if (RegionSampleCompiler.TryReadRegion(
                    bytes: bytes,
                    destinationWidth: 384,
                    destinationHeight: 384,
                    groupsX: 16,
                    groupsY: 16,
                    operation: operation,
                    sourceWidth: 128,
                    sourceHeight: 128,
                    region: out var _))
            {
                throw new InvalidOperationException(message: "region integer load admitted zero depth");
            }

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: bytes[8..],
                value: 1);
        }
    }

    private static void VerifyRegionSampleGpu(
        nint queue,
        RegionSampleCompiler.Operation operation)
    {
        const int readbackBytes = 2048;
        const uint rowPitch = 256;
        nint source = 0, target = 0, readback = 0;

        try
        {
            var from = new ResourceDescription
            {
                Dimension = 3, Width = 4, Height = 8, DepthOrArraySize = 1, MipLevels = 1,
                Format = RegionInputFormat, SampleCount = 1
            };

            var to = from;
            to.Width = 8;
            to.Height = 8;
            to.Format = RegionOutputFormat;
            to.Flags = 4;

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: from,
                    heapKind: 1,
                    state: 0,
                    output: &source),
                operation: "region probe BC6H source");

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: to,
                    heapKind: 1,
                    state: 0,
                    output: &target),
                operation: "region probe RGBA16 target");

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: readbackBytes),
                    heapKind: 3,
                    state: CopyDestination,
                    output: &readback),
                operation: "region probe readback");

            RequireHostObject(
                value: source,
                name: "region probe source");

            RequireHostObject(
                value: target,
                name: "region probe target");

            RequireHostObject(
                value: readback,
                name: "region probe readback");

            var sourceFootprint = new HostTextureTransferFootprint(
                Subresource: 0,
                Format: RegionInputFormat,
                Width: 4,
                Height: 8,
                RowPitch: rowPitch,
                Offset: 0);

            var targetFootprint = new HostTextureTransferFootprint(
                Subresource: 0,
                Format: RegionOutputFormat,
                Width: 8,
                Height: 8,
                RowPitch: rowPitch,
                Offset: 0);

            // All-zero BC6H block: zero RGB, implicit alpha one. Destination starts at zero alpha.
            using (var staging = AcquireUtilityContext(
                       uploadBytes: readbackBytes,
                       descriptorCount: 0))
            {
                MapPlanarColorUpload(
                    host: staging.Upload,
                    snapshot: new byte[readbackBytes]);

                TransitionHostResource(
                    list: staging.List,
                    resource: target,
                    before: 0,
                    after: CopyDestination);

                RecordHostTextureTransfer(
                    list: staging.List,
                    texture: target,
                    buffer: staging.Upload,
                    bufferBytes: readbackBytes,
                    footprint: targetFootprint,
                    upload: true);

                TransitionHostResource(
                    list: staging.List,
                    resource: target,
                    before: CopyDestination,
                    after: 0);

                staging.SubmitAndWait(queue: queue);
            }

            using (var staging = AcquireUtilityContext(
                       uploadBytes: readbackBytes,
                       descriptorCount: 0))
            {
                var sourceData = new byte[readbackBytes];

                if (operation != RegionSampleCompiler.Operation.Filtered)
                {
                    // BC6H mode 11: two identical unsigned 10-bit red endpoints, all indices zero.
                    // Second block row is nonzero red, first row remains zero RGB.
                    const ulong redBlock = 3UL | (256UL << 5) | (256UL << 35);

                    BinaryPrimitives.WriteUInt64LittleEndian(
                        destination: sourceData.AsSpan(start: (int)rowPitch),
                        value: redBlock);
                }

                MapPlanarColorUpload(
                    host: staging.Upload,
                    snapshot: sourceData);

                TransitionHostResource(
                    list: staging.List,
                    resource: source,
                    before: 0,
                    after: CopyDestination);

                RecordHostTextureTransfer(
                    list: staging.List,
                    texture: source,
                    buffer: staging.Upload,
                    bufferBytes: readbackBytes,
                    footprint: sourceFootprint,
                    upload: true);

                TransitionHostResource(
                    list: staging.List,
                    resource: source,
                    before: CopyDestination,
                    after: 0);

                staging.SubmitAndWait(queue: queue);
            }

            Span<byte> constants = stackalloc byte[256];
            constants.Clear();

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: constants,
                value: 3);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: constants[4..],
                value: 5);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: constants[8..],
                value: 1);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: constants[16..],
                value: 3);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: constants[20..],
                value: 2);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: constants[32..],
                value: 0.25f);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: constants[36..],
                value: 0.25f);

            using (var dispatch = AcquireUtilityContext(
                       uploadBytes: 256,
                       descriptorCount: 2))
            {
                MapPlanarColorUpload(
                    host: dispatch.Upload,
                    snapshot: constants);

                RecordRegionSampleDispatch(
                    list: dispatch.List,
                    heapValue: dispatch.Heap,
                    upload: dispatch.Upload,
                    input: source,
                    output: target,
                    x: 1,
                    y: 1,
                    operation: operation);

                TransitionHostResource(
                    list: dispatch.List,
                    resource: target,
                    before: 0,
                    after: CopySource);

                RecordHostTextureTransfer(
                    list: dispatch.List,
                    texture: target,
                    buffer: readback,
                    bufferBytes: readbackBytes,
                    footprint: targetFootprint,
                    upload: false);

                TransitionHostResource(
                    list: dispatch.List,
                    resource: target,
                    before: CopySource,
                    after: 0);

                dispatch.SubmitAndWait(queue: queue);
            }

            CheckHostResult(
                resultCode: _host->GetDeviceRemovedReason(),
                operation: "region probe device status");

            var buffer = (ID3D12Resource*)readback;
            var range = new D3D12_RANGE { End = readbackBytes };
            void* mapped = null;

            CheckHostResult(
                resultCode: buffer->Map(
                    Subresource: 0,
                    pReadRange: &range,
                    ppData: &mapped),
                operation: "region probe map");

            try
            {
                if (mapped == null)
                {
                    throw new InvalidOperationException(message: "region probe null readback");
                }

                for (var y = 0; y < 8; y++)
                {
                    for (var x = 0; x < 8; x++)
                    {
                        var pixel = new ReadOnlySpan<ushort>(
                            pointer: (byte*)mapped + y * rowPitch + x * 8,
                            length: 4);

                        var inside = x is >= 3 and < 6 && y is >= 2 and < 7;

                        var alpha = inside
                            ? 0x3C00
                            : 0;

                        var red = inside
                            && ((operation == RegionSampleCompiler.Operation.Load && y == 6)
                                || (operation == RegionSampleCompiler.Operation.LoadFlipY && y == 2));

                        var validRed = red
                            ? pixel[index: 0] != 0 && pixel[index: 0] < 0x7C00
                            : pixel[index: 0] == 0;

                        if (!validRed || pixel[index: 1] != 0 || pixel[index: 2] != 0 || pixel[index: 3] != alpha)
                        {
                            throw new InvalidOperationException(
                                message: $"region {operation} probe mismatch at {x},{y}");
                        }
                    }
                }
            }
            finally
            {
                var written = default(D3D12_RANGE);

                buffer->Unmap(
                    Subresource: 0,
                    pWrittenRange: &written);
            }
        }
        finally
        {
            ReleaseHostObject(value: readback);
            ReleaseHostObject(value: target);
            ReleaseHostObject(value: source);
        }
    }

    private sealed class PendingRegionImage(
        nint host,
        nint queue,
        uint width,
        uint height,
        TextureTransferBackingProof? backing = null)
    {
        internal readonly TextureTransferBackingProof? Backing = backing;

        internal readonly nint Host = host;

        internal readonly nint Queue = queue;

        private readonly ulong[] _coverage = new ulong[checked((int)(((ulong)width * height + 63) / 64))];

        private readonly uint _height = height;

        private readonly uint _width = width;

        internal bool Diagnostic;

        private ulong _written;

        internal bool Add(
            RegionSampleCompiler.Region region)
        {
            for (var row = region.Y; row < region.Y + region.Height; row++)
            {
                var start = (ulong)row * _width + region.X;
                var end = start + region.Width;

                while (start < end)
                {
                    var word = checked((int)(start >> 6));
                    var shift = (int)(start & 63);

                    var length = (int)Math.Min(
                        val1: end - start,
                        val2: (ulong)(64 - shift));

                    var mask = (length == 64
                            ? ulong.MaxValue
                            : (1UL << length) - 1)
                        << shift;

                    _written += (uint)BitOperations.PopCount(value: mask & ~_coverage[word]);
                    _coverage[word] |= mask;
                    start += (uint)length;
                }
            }

            return _written == (ulong)_width * _height;
        }
    }
}
