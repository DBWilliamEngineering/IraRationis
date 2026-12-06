/*
 * @file RegionSampleCompute.cs
 * @description Executes the verified HDR rectangle sampler with ordered region ownership.
 * @author Damon William
 * @date 2026-12-03
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Buffers.Binary;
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
    private static readonly Lazy<(nint Root, nint Pipeline)> RegionSamplePipeline = new(static () =>
        CreateRegionPipeline(RegionSampleCompiler.Operation.Filtered));
    private static readonly Lazy<(nint Root, nint Pipeline)> RegionLoadPipeline = new(static () =>
        CreateRegionPipeline(RegionSampleCompiler.Operation.Load));
    private static readonly Lazy<(nint Root, nint Pipeline)> RegionFlipLoadPipeline = new(static () =>
        CreateRegionPipeline(RegionSampleCompiler.Operation.LoadFlipY));
    // All accesses use TextureSubresourceWriterGate. A partial image has no normal writer.
    private static readonly Dictionary<(nint Resource, long Generation), PendingRegionImage>
        PendingRegionImages = new();

    private static (nint Root, nint Pipeline) CreateRegionPipeline(RegionSampleCompiler.Operation operation)
    {
        var access = operation == RegionSampleCompiler.Operation.Filtered
            ? D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_SAMPLE
            : D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_LOAD;

        if (!SupportsHostTextureAccess(RegionInputFormat, access))
        {
            throw new NotSupportedException($"region sampler requires {access} for format={RegionInputFormat}");
        }

        return CreateImageComputePipeline(RegionSampleCompiler.GetHostSource(operation), RegionOutputFormat);
    }

    private static (nint Root, nint Pipeline) GetRegionPipeline(RegionSampleCompiler.Operation operation)
    {
        return operation switch
        {
            RegionSampleCompiler.Operation.Filtered => RegionSamplePipeline.Value,
            RegionSampleCompiler.Operation.Load => RegionLoadPipeline.Value,
            RegionSampleCompiler.Operation.LoadFlipY => RegionFlipLoadPipeline.Value,
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
    }

    private static bool RejectRegionSample(string reason)
    {
        Console.Error.WriteLine($"[graphics] IRX-REGION-SAMPLE refused: {reason}.");

        return false;
    }

    private static bool TryRecordRegionSample(nint self, RecordedCommandState state, ComputePipelineState metadata,
        uint x, uint y, uint z, uint flags)
    {
        if (_host == null || Host(self) == 0 || !CanExecuteDirectCompute(self) || flags != 0 || z != 1 ||
            x is 0 or > 128 || y is 0 or > 128 || state.Compute.Signature != metadata.Root ||
            !IsRootSignature(metadata.Root) || state.Compute.Tables.Count != 1 ||
            !state.Compute.Tables.TryGetValue(0, out var table) || table == 0 ||
            table > (ulong)nint.MaxValue - 96 || state.Compute.Constants.Count != 0 || state.Compute.Views.Count != 0 ||
            state.MemoryBoundaries.Count >= MaximumMemoryOperations)
        {
            return RejectRegionSample("dispatch/root table contract");
        }

        var classification = Volatile.Read(ref metadata.Shader.RegionSampleClassification);

        if (classification == 0)
        {
            classification = RegionSampleCompiler.TryClassify(metadata.Shader.Bytes, out var classified)
                ? (int)classified
                : -1;
            Interlocked.CompareExchange(ref metadata.Shader.RegionSampleClassification, classification, 0);
        }

        if (Convert.ToHexString(SHA256.HashData(RootSignatureBlob(metadata.Root))) != RegionSampleCompiler.RootHash ||
            classification <= 0)
        {
            return RejectRegionSample("shader/root identity");
        }

        var operation = (RegionSampleCompiler.Operation)classification;

        if (!TryGetTextureSource(state, table + RegionSampleCompiler.SourceOffset, out var input) ||
            input is not { Kind: RegionPlacedSrvKind, Description: { Length: 40 } srv } ||
            !TryGetTextureView(input, out var format) || format != RegionInputFormat ||
            ReadDescriptorUInt32(srv, 8) != RegionDefaultMapping || ReadDescriptorUInt32(srv, 16) != 0 ||
            ReadDescriptorUInt32(srv, 20) != 1 || ReadDescriptorUInt32(srv, 24) != 0
            || ReadDescriptorUInt32(srv, 28) != 0)
        {
            return RejectRegionSample("t71 placed BC6H single-mip view");
        }

        var outputHandle = table + RegionSampleCompiler.DestinationOffset;

        if (!TryReadMappingRecord(outputHandle, out DescriptorToken token) || token.Tag != DescriptorTag
                                                                           || token.Kind != RegionUavKind)
        {
            return RejectRegionSample("u6 token");
        }

        DescriptorMetadata? record;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(token.Id, out record);
        }

        if (record is not { Kind: RegionUavKind, Description: { Length: 40 } uav } || record.Counter != 0 ||
            !IsResource(record.Resource) || record.Resource == input.Resource ||
            ReadDescriptorUInt32(uav, 0) != RegionOutputFormat || ReadDescriptorUInt32(uav, 4) != 4 ||
            ReadDescriptorUInt32(uav, 8) != 0 || ReadDescriptorUInt32(uav, 12) != 0 ||
            !TryReadConstantDescriptor(table + RegionSampleCompiler.ConstantsOffset, RegionSampleCompiler.ConstantBytes,
                out var constants) ||
            constants.Size != RegionSampleCompiler.ConstantBytes)
        {
            return RejectRegionSample("u6 RGBA16_FLOAT view or b5 constants");
        }

        var source = (ResourceObject*)input.Resource;
        var destination = (ResourceObject*)record.Resource;
        var from = source->Description;
        var to = destination->Description;

        if (source->Generation != input.Generation || destination->Generation != record.ResourceGeneration ||
            from.Format != RegionInputFormat || from.MipLevels != 1 || from.Layout != 0x105 || (from.Flags & 7U) != 0 ||
            to.Dimension != 3 || to.Format != RegionOutputFormat || to.DepthOrArraySize != 1 || to.MipLevels != 1 ||
            to.SampleCount != 1 || to.SampleQuality != 0 || to.Layout != 0x102 || (to.Flags & 6U) != 4U ||
            to.Width is 0 or > RegionSampleCompiler.MaximumExtent
            || to.Height is 0 or > RegionSampleCompiler.MaximumExtent ||
            source->Address == 0 || destination->Address == 0 ||
            !ResourceFootprint(from, out var fromFootprint) || !ResourceFootprint(to, out var toFootprint) ||
            fromFootprint.Size == 0 || toFootprint.Size == 0 ||
            fromFootprint.Size > ulong.MaxValue - source->Address
            || toFootprint.Size > ulong.MaxValue - destination->Address ||
            (source->Address < destination->Address + toFootprint.Size
             && destination->Address < source->Address + fromFootprint.Size))
        {
            return RejectRegionSample("resource shape, generation or virtual overlap");
        }

        if (!TryProveTextureTransferBacking(source, destination, out var proof, out var reason,
                true))
        {
            return RejectRegionSample($"physical backing: {reason}");
        }

        TraceGraphicsSuccess($"[graphics] IRX-REGION-SAMPLE backing admission: {reason}; " +
                             $"operation={operation}; inputGeneration={source->Generation}; " +
                             $"inputDescriptor={input.Token}; inputAddress=0x{source->Address:X}; " +
                             $"inputExtent={from.Width}x{from.Height}; generation={destination->Generation}; " +
                             $"address=0x{destination->Address:X}.");
        _ = GetRegionPipeline(operation);
        var output = new TextureSource(outputHandle, token.Id, token.Kind, record.Resource, record.ResourceGeneration,
            record.Description);
        state.RetainObject(input.Resource);
        state.RetainObject(output.Resource);
        var boundary = new RegionSampleBoundary(input, output, table + RegionSampleCompiler.ConstantsOffset, x, y,
            source->Address, destination->Address, proof, operation);
        SealMemoryBoundary(self, state, null, null, new DeferredCopy(0, 0, 0, RegionSample: boundary));

        return true;
    }

    private static void ExecuteRegionSample(nint queue, RegionSampleBoundary boundary)
    {
        if (queue == 0 || !IsTextureSourceCurrent(boundary.Input) || !IsTextureSourceCurrent(boundary.Output))
        {
            throw new InvalidOperationException("region sample stale bindings");
        }

        var source = (ResourceObject*)boundary.Input.Resource;
        var destination = (ResourceObject*)boundary.Output.Resource;

        var currentBacking = boundary.Backing;

        if (source->Address != boundary.InputAddress || destination->Address != boundary.OutputAddress)
        {
            throw new InvalidOperationException("region sample addresses changed");
        }

        if (currentBacking is { } proof)
        {
            if (!TryRefreshTextureTransferBacking(source, destination, proof, out var refreshed))
            {
                throw new InvalidOperationException(
                    "region sample backing unavailable or changed at ordered submission");
            }

            currentBacking = refreshed;
        }
        else if (!HasOwnedTextureBacking(source) || !HasOwnedTextureBacking(destination))
        {
            throw new InvalidOperationException("region sample backing ownership lost");
        }

        Span<byte> upload = stackalloc byte[256];
        upload.Clear();
        var bytes = upload[..RegionSampleCompiler.ConstantBytes];

        if (!TryReadConstantDescriptor(boundary.ConstantHandle, bytes.Length, out var cbv) || cbv.Size != bytes.Length
            ||
            !TryReadGuestMemory(cbv.Address, bytes)
            || !TryReadConstantDescriptor(boundary.ConstantHandle, bytes.Length, out var after) ||
            !MatchesConstantDescriptor(cbv, after) || !RegionSampleCompiler.TryReadRegion(bytes,
                checked((uint)destination->Description.Width), destination->Description.Height, boundary.GroupsX,
                boundary.GroupsY, boundary.Operation, checked((uint)source->Description.Width),
                source->Description.Height, out var region))
        {
            throw new InvalidOperationException(
                $"region sample b5 bounds/transform refused; bytes={Convert.ToHexString(bytes)}");
        }

        CheckHostResult(MaterializeHostResource(boundary.Input.Resource, out var inputHost), "region sample source");
        CheckHostResult(MaterializeHostResource(boundary.Output.Resource, out var outputHost),
            "region sample destination");
        RequireHostObject(inputHost, "region sample source");
        RequireHostObject(outputHost, "region sample destination");

        if (inputHost == outputHost)
        {
            throw new InvalidOperationException("region sample host alias");
        }

        var binding = new PlanarColorTextureBinding(boundary.Input, inputHost);

        if (!TryPrepareOrderedSampledTextureSource(queue, binding, out var sourceReason,
                currentBacking?.SourceRuns ?? default))
        {
            Console.Error.WriteLine($"[graphics] DGTE SOURCE AUTHORITY: operation={boundary.Operation}; " +
                                    $"descriptor={boundary.Input.Token}; generation={boundary.Input.Generation}; " +
                                    $"address=0x{source->Address:X}; format={source->Description.Format}; " +
                                    $"layout=0x{source->Description.Layout:X}; flags=0x{source->Description.Flags:X}; " +
                                    $"extent={source->Description.Width}x{source->Description.Height}; " +
                                    $"queue=0x{queue:X}; outputGeneration={boundary.Output.Generation}; " +
                                    $"outputAddress=0x{destination->Address:X}; " +
                                    $"groups={boundary.GroupsX}x{boundary.GroupsY}; " +
                                    $"reason={sourceReason}.");
            ReportTextureBackingFailure(queue, [binding]);

            if (TryOmitUnavailableProducer("RegionSample", sourceReason))
            {
                return;
            }

            throw new InvalidOperationException($"region sample source authority refused: {sourceReason}");
        }

        var key = (boundary.Output.Resource, boundary.Output.Generation);
        PendingRegionImage? pending;

        lock (TextureSubresourceWriterGate)
        {
            if (PendingRegionImages.TryGetValue(key, out pending))
            {
                if (pending.Host != outputHost || pending.Queue != queue ||
                    !MatchesRegionDestinationProof(pending.Backing, currentBacking))
                {
                    throw new InvalidOperationException("region sample partial image host, queue or backing changed");
                }
            }
            else
            {
                if (!CheckDecorationDestination(boundary.Output.Resource, 0, queue, out _))
                {
                    throw new InvalidOperationException("region sample destination writer conflict");
                }

                // Existing full content permits a partial overwrite; otherwise collect exact coverage.
                if (!TryReadDecorationProducer(boundary.Output.Resource, 0, queue, out _))
                {
                    if (PendingRegionImages.Count >= MaximumPendingRegionImages)
                    {
                        throw new InvalidOperationException("region sample pending image budget exhausted");
                    }

                    pending = new PendingRegionImage(outputHost, queue, checked((uint)destination->Description.Width),
                        destination->Description.Height, currentBacking);
                    PendingRegionImages.Add(key, pending);
                }
            }
        }

        if (!IsTextureSourceCurrent(boundary.Input) || !IsTextureSourceCurrent(boundary.Output) ||
            (currentBacking is { } finalProof && !IsTextureTransferBackingCurrent(source, destination, finalProof)))
        {
            throw new InvalidOperationException("region sample backing or bindings changed during source preparation");
        }

        using var utility = AcquireUtilityContext(256, 2);
        MapPlanarColorUpload(utility.Upload, upload);
        RecordRegionSampleDispatch(utility.List, utility.Heap, utility.Upload, inputHost, outputHost, boundary.GroupsX,
            boundary.GroupsY, boundary.Operation);
        utility.SubmitAndWait(queue);
        CheckHostResult(_host->GetDeviceRemovedReason(), "region sample device status");

        if (!IsTextureSourceCurrent(boundary.Input) || !IsTextureSourceCurrent(boundary.Output) ||
            (currentBacking is { } completedProof
             && !IsTextureTransferBackingCurrent(source, destination, completedProof)))
        {
            throw new InvalidOperationException("region sample backing changed before completion publication");
        }

        lock (TextureSubresourceWriterGate)
        {
            if (pending != null && (!PendingRegionImages.TryGetValue(key, out var current)
                                    || !ReferenceEquals(current, pending)))
            {
                throw new InvalidOperationException("region sample destination ownership changed during submission");
            }

            var complete = pending == null || pending.Add(region);

            if (complete)
            {
                _ = PendingRegionImages.Remove(key);
                // Semantic lowering is not yet differential-validated against guest HDR samples.
                // Do not promote candidate results to authoritative color content.
                MarkDecorationDiagnosticWrite(queue, boundary.Output.Resource, 0);
            }

            var observations = Interlocked.Increment(ref _colorRegionCompletions);

            if (!AllowIncompleteOperations || TraceEveryGraphicsRefusal || observations <= 4 || (observations & (observations - 1)) == 0)
            {
                Console.Error.WriteLine(
                    $"[graphics] IRX-REGION-SAMPLE GPU COMPLETED operation={boundary.Operation}; generation={destination->Generation}; queue=0x{queue:X}; " +
                    $"rect={region.X},{region.Y},{region.Width},{region.Height}; completeCoverage={complete}; diagnostic=True; b5={Convert.ToHexString(bytes)}; observations={observations}.");
            }
        }

        Interlocked.Increment(ref _dispatches);
    }

    private static void RecordRegionSampleDispatch(nint list, nint heapValue, nint upload, nint input, nint output,
        uint x, uint y, RegionSampleCompiler.Operation operation)
    {
        const uint shaderRead = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
        const uint unordered = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
        var pipeline = GetRegionPipeline(operation);
        var heap = (ID3D12DescriptorHeap*)heapValue;
        var cpu = heap->GetCPUDescriptorHandleForHeapStart();
        var srv = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = (DXGI_FORMAT)RegionInputFormat, ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
            Shader4ComponentMapping = RegionDefaultMapping
        };
        srv.Anonymous.Texture2D.MipLevels = 1;
        _host->CreateShaderResourceView((ID3D12Resource*)input, &srv, cpu);
        cpu.ptr += _host->GetDescriptorHandleIncrementSize(0);
        var uav = new D3D12_UNORDERED_ACCESS_VIEW_DESC
        {
            Format = (DXGI_FORMAT)RegionOutputFormat, ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D
        };
        _host->CreateUnorderedAccessView((ID3D12Resource*)output, null, &uav, cpu);
        TransitionHostResource(list, input, 0, shaderRead, 0);
        TransitionHostResource(list, output, 0, unordered, 0);
        var commands = (ID3D12GraphicsCommandList*)list;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetComputeRootSignature((ID3D12RootSignature*)pipeline.Root);
        commands->SetPipelineState((ID3D12PipelineState*)pipeline.Pipeline);
        commands->SetComputeRootConstantBufferView(0, ((ID3D12Resource*)upload)->GetGPUVirtualAddress());
        commands->SetComputeRootDescriptorTable(1, heap->GetGPUDescriptorHandleForHeapStart());
        commands->Dispatch(x, y, 1);
        TransitionHostResource(list, output, unordered, 0, 0);
        TransitionHostResource(list, input, shaderRead, 0, 0);
    }

    private static void VerifyRegionSampleContracts(nint queue)
    {
        Span<byte> bytes = stackalloc byte[RegionSampleCompiler.ConstantBytes];
        bytes.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 128);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[4..], 128);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[32..], 1f / 128);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[36..], 1f / 128);
        var pending = new PendingRegionImage(0, 0, 384, 384);

        for (var row = 0U; row < 3; row++)
        {
            for (var col = 0U; col < 3; col++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes[16..], col * 128);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes[20..], row * 128);

                if (!RegionSampleCompiler.TryReadRegion(bytes, 384, 384, 16, 16, out var region) ||
                    pending.Add(region) != (row == 2 && col == 2) || pending.Add(region) != (row == 2 && col == 2))
                {
                    throw new InvalidOperationException("region sample coverage failed");
                }
            }
        }

        BinaryPrimitives.WriteUInt32LittleEndian(bytes[16..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[20..], 0);

        if (!RegionSampleCompiler.TryReadRegion(bytes, 384, 384, 8, 32, out var clipped) ||
            clipped.Width != 64 || clipped.Height != 128)
        {
            throw new InvalidOperationException("region sample dispatched coverage differs from actual clipped lanes");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(bytes[16..], 257);

        if (RegionSampleCompiler.TryReadRegion(bytes, 384, 384, 16, 16, out _))
        {
            throw new InvalidOperationException("out of bounds region admitted");
        }

        VerifyRegionLoadParameters();
        VerifyRegionSampleGpu(queue, RegionSampleCompiler.Operation.Filtered);
        VerifyRegionSampleGpu(queue, RegionSampleCompiler.Operation.Load);
        VerifyRegionSampleGpu(queue, RegionSampleCompiler.Operation.LoadFlipY);
        Console.WriteLine(
            "[graphics-probe] Region sample and both BC6H integer load variants passed GPU readback (no guest differential validation).");
    }

    private static void VerifyRegionLoadParameters()
    {
        Span<byte> bytes = stackalloc byte[RegionSampleCompiler.ConstantBytes];
        bytes.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 128);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[4..], 128);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[8..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[16..], 128);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[20..], 256);
        // Unused transform data must not affect integer loads.
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[32..], 0x7FC00000);

        foreach (var operation in new[]
                     { RegionSampleCompiler.Operation.Load, RegionSampleCompiler.Operation.LoadFlipY })
        {
            if (!RegionSampleCompiler.TryReadRegion(bytes, 384, 384, 8, 16, operation, 128, 128, out var region) ||
                region != new RegionSampleCompiler.Region(128, 256, 64, 128) ||
                RegionSampleCompiler.TryReadRegion(bytes, 384, 384, 8, 16, operation, 128, 127, out _))
            {
                throw new InvalidOperationException("region integer load bounds or clipped coverage failed");
            }

            BinaryPrimitives.WriteUInt32LittleEndian(bytes[12..], 1);

            if (RegionSampleCompiler.TryReadRegion(bytes, 384, 384, 16, 16, operation, 128, 128, out _))
            {
                throw new InvalidOperationException("region integer load admitted an unexposed mip");
            }

            BinaryPrimitives.WriteUInt32LittleEndian(bytes[12..], 0);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes[8..], 0);

            if (RegionSampleCompiler.TryReadRegion(bytes, 384, 384, 16, 16, operation, 128, 128, out _))
            {
                throw new InvalidOperationException("region integer load admitted zero depth");
            }

            BinaryPrimitives.WriteUInt32LittleEndian(bytes[8..], 1);
        }
    }

    private static void VerifyRegionSampleGpu(nint queue, RegionSampleCompiler.Operation operation)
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
            CheckHostResult(CreateHostResource(from, 1, 0, &source), "region probe BC6H source");
            CheckHostResult(CreateHostResource(to, 1, 0, &target), "region probe RGBA16 target");
            CheckHostResult(CreateHostResource(HostBufferDescription(readbackBytes), 3, CopyDestination, &readback),
                "region probe readback");
            RequireHostObject(source, "region probe source");
            RequireHostObject(target, "region probe target");
            RequireHostObject(readback, "region probe readback");
            var sourceFootprint = new HostTextureTransferFootprint(0, RegionInputFormat, 4, 8, rowPitch, 0);
            var targetFootprint = new HostTextureTransferFootprint(0, RegionOutputFormat, 8, 8, rowPitch, 0);

            // All-zero BC6H block: zero RGB, implicit alpha one. Destination starts at zero alpha.
            using (var staging = AcquireUtilityContext(readbackBytes, 0))
            {
                MapPlanarColorUpload(staging.Upload, new byte[readbackBytes]);
                TransitionHostResource(staging.List, target, 0, CopyDestination);
                RecordHostTextureTransfer(staging.List, target, staging.Upload, readbackBytes, targetFootprint, true);
                TransitionHostResource(staging.List, target, CopyDestination, 0);
                staging.SubmitAndWait(queue);
            }

            using (var staging = AcquireUtilityContext(readbackBytes, 0))
            {
                var sourceData = new byte[readbackBytes];

                if (operation != RegionSampleCompiler.Operation.Filtered)
                {
                    // BC6H mode 11: two identical unsigned 10-bit red endpoints, all indices zero.
                    // Second block row is nonzero red, first row remains zero RGB.
                    const ulong redBlock = 3UL | (256UL << 5) | (256UL << 35);
                    BinaryPrimitives.WriteUInt64LittleEndian(sourceData.AsSpan((int)rowPitch), redBlock);
                }

                MapPlanarColorUpload(staging.Upload, sourceData);
                TransitionHostResource(staging.List, source, 0, CopyDestination);
                RecordHostTextureTransfer(staging.List, source, staging.Upload, readbackBytes, sourceFootprint, true);
                TransitionHostResource(staging.List, source, CopyDestination, 0);
                staging.SubmitAndWait(queue);
            }

            Span<byte> constants = stackalloc byte[256];
            constants.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(constants, 3);
            BinaryPrimitives.WriteUInt32LittleEndian(constants[4..], 5);
            BinaryPrimitives.WriteUInt32LittleEndian(constants[8..], 1);
            BinaryPrimitives.WriteUInt32LittleEndian(constants[16..], 3);
            BinaryPrimitives.WriteUInt32LittleEndian(constants[20..], 2);
            BinaryPrimitives.WriteSingleLittleEndian(constants[32..], 0.25f);
            BinaryPrimitives.WriteSingleLittleEndian(constants[36..], 0.25f);

            using (var dispatch = AcquireUtilityContext(256, 2))
            {
                MapPlanarColorUpload(dispatch.Upload, constants);
                RecordRegionSampleDispatch(dispatch.List, dispatch.Heap, dispatch.Upload, source, target, 1, 1,
                    operation);
                TransitionHostResource(dispatch.List, target, 0, CopySource);
                RecordHostTextureTransfer(dispatch.List, target, readback, readbackBytes, targetFootprint, false);
                TransitionHostResource(dispatch.List, target, CopySource, 0);
                dispatch.SubmitAndWait(queue);
            }

            CheckHostResult(_host->GetDeviceRemovedReason(), "region probe device status");
            var buffer = (ID3D12Resource*)readback;
            var range = new D3D12_RANGE { End = readbackBytes };
            void* mapped = null;
            CheckHostResult(buffer->Map(0, &range, &mapped), "region probe map");

            try
            {
                if (mapped == null)
                {
                    throw new InvalidOperationException("region probe null readback");
                }

                for (var y = 0; y < 8; y++)
                {
                    for (var x = 0; x < 8; x++)
                    {
                        var pixel = new ReadOnlySpan<ushort>((byte*)mapped + y * rowPitch + x * 8, 4);
                        var inside = x is >= 3 and < 6 && y is >= 2 and < 7;
                        var alpha = inside ? 0x3C00 : 0;
                        var red = inside && ((operation == RegionSampleCompiler.Operation.Load && y == 6) ||
                                             (operation == RegionSampleCompiler.Operation.LoadFlipY && y == 2));
                        var validRed = red ? pixel[0] != 0 && pixel[0] < 0x7C00 : pixel[0] == 0;

                        if (!validRed || pixel[1] != 0 || pixel[2] != 0 || pixel[3] != alpha)
                        {
                            throw new InvalidOperationException($"region {operation} probe mismatch at {x},{y}");
                        }
                    }
                }
            }
            finally
            {
                var written = default(D3D12_RANGE);
                buffer->Unmap(0, &written);
            }
        }
        finally
        {
            ReleaseHostObject(readback);
            ReleaseHostObject(target);
            ReleaseHostObject(source);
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
        internal bool Diagnostic;
        private readonly ulong[] _coverage = new ulong[checked((int)(((ulong)width * height + 63) / 64))];
        private readonly uint _height = height;
        private readonly uint _width = width;
        private ulong _written;

        internal bool Add(RegionSampleCompiler.Region region)
        {
            for (var row = region.Y; row < region.Y + region.Height; row++)
            {
                var start = (ulong)row * _width + region.X;
                var end = start + region.Width;

                while (start < end)
                {
                    var word = checked((int)(start >> 6));
                    var shift = (int)(start & 63);
                    var length = (int)Math.Min(end - start, (ulong)(64 - shift));
                    var mask = (length == 64 ? ulong.MaxValue : (1UL << length) - 1) << shift;
                    _written += (uint)BitOperations.PopCount(mask & ~_coverage[word]);
                    _coverage[word] |= mask;
                    start += (uint)length;
                }
            }

            return _written == (ulong)_width * _height;
        }
    }
}
