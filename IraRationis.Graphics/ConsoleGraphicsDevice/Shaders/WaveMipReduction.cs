// /*
//  * @file WaveMipReduction.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\WaveMipReduction.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file WaveMipReduction.cs
 * @description Validates guest mip reduction commands and publishes their completed texture writes.
 * @author Damon William
 * @date 2026-12-03
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Collections.Immutable;
using System.Security.Cryptography;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Diagnostics.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Compute;
using TerraFX.Interop.DirectX;
using MappedBackingRun = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const string WaveMipRootHash = "6D7FD31D026631AB5C796B657D85159D02FA2ECB33A912BA8B2C1C88A1AD6159";

    private static readonly Lazy<(nint Root, nint Pipeline)> WaveMipPipeline
        = new(valueFactory: () => CreateWaveMipPipeline(levels: 4));

    private static readonly Lazy<(nint Root, nint Pipeline)> ThreeLevelWaveMipPipeline =
        new(valueFactory: () => CreateWaveMipPipeline(levels: 3));

    private static bool RejectWaveMip(
        string reason)
    {
        Console.Error.WriteLine(value: $"[graphics] IRX-GFX-COMPUTE-R23: REFUSED wave mip: {reason}.");

        return false;
    }

    private static bool TrySnapshotWaveMipBacking(
        ResourceObject* resource,
        ulong bytes,
        out ImmutableArray<MappedBackingRun> backing)
    {
        backing = default(ImmutableArray<MappedBackingRun>);

        if (HasOwnedTextureBacking(resource: resource))
        {
            return true;
        }

        var describe = _describeTextureMappedBackingPair;

        if (describe == null)
        {
            return false;
        }

        (var first, var second) = describe(
            arg1: resource->Address,
            arg2: bytes,
            arg3: resource->Address,
            arg4: bytes);

        if (first.Status != "complete"
            || second.Status != "complete"
            || !CoversBacking(
                runs: first.Runs,
                bytes: bytes)
            || !CoversBacking(
                runs: second.Runs,
                bytes: bytes)
            || CompareMappedBacking(
                current: first.Runs,
                previous: second.Runs)
            != TextureBackingMatch.Exact)
        {
            return false;
        }

        backing = first.Runs;

        return true;
    }

    private static bool TryRecordWaveMipReduction(
        nint self,
        RecordedCommandState state,
        ComputePipelineState metadata,
        uint x,
        uint y,
        uint z,
        uint flags)
    {
        var levels = WaveMipReductionCompiler.GetLevelCount(hash: metadata.Hash);

        if (levels == 0)
        {
            return RejectWaveMip(reason: "unknown variant");
        }

        var constantOffset = WaveMipReductionCompiler.ConstantOffset(levels: levels);

        if (_host == null
            || Host(value: self) == 0
            || !CanExecuteDirectCompute(list: self)
            || flags != 0
            || state.Compute.Signature != metadata.Root
            || !IsRootSignature(value: metadata.Root)
            || state.Compute.Tables.Count != 1
            || !state.Compute.Tables.TryGetValue(
                key: 0,
                value: out var table)
            || table == 0
            || table > (ulong)nint.MaxValue - constantOffset - 32
            || state.Compute.Constants.Count != 0
            || state.Compute.Views.Count != 0
            || state.MemoryBoundaries.Count >= MaximumMemoryOperations)
        {
            return RejectWaveMip(reason: "dispatch, root bindings or boundary budget");
        }

        var root = RootSignatureBlob(value: metadata.Root);

        if (root.Length != 1304
            || Convert.ToHexString(inArray: SHA256.HashData(source: root)) != WaveMipRootHash
            || Convert.ToHexString(inArray: SHA256.HashData(source: metadata.Shader.Bytes)) != metadata.Hash)
        {
            return RejectWaveMip(reason: "shader or root identity");
        }

        if (!TryGetTextureSource(
                state: state,
                handle: table,
                source: out var input)
            || input is not { Kind: 18 }
            || input.Description is not { Length: 40 } srv
            || ReadDescriptorUInt32(
                bytes: srv,
                offset: 0)
            != 28
            || ReadDescriptorUInt32(
                bytes: srv,
                offset: 4)
            != 4
            || ReadDescriptorUInt32(
                bytes: srv,
                offset: 8)
            != 5768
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
            != 0
            || !TryReadConstantDescriptor(
                address: table + constantOffset,
                minimum: WaveMipReductionCompiler.GuestConstantBytes,
                descriptor: out var cbv)
            || cbv.Size != WaveMipReductionCompiler.GuestConstantBytes)
        {
            return RejectWaveMip(reason: "single linear RGBA8 SRV or 96-byte CBV unavailable");
        }

        var resource = (ResourceObject*)input.Resource;
        var description = resource->Description;

        var mip = ReadDescriptorUInt32(
            bytes: srv,
            offset: 16);

        if (!IsIdentityCopySurface(description: description)
            || (description.Flags & 4U) == 0
            || HostTextureViewFormats.BackingFormat(guest: description) is not (27 or 28)
            || mip >= description.MipLevels
            || description.MipLevels - mip <= (uint)levels
            || !WaveMipReductionCompiler.TryValidateExtent(
                width: (uint)Math.Max(
                    val1: 1UL,
                    val2: description.Width >> (int)mip),
                height: Math.Max(
                    val1: 1U,
                    val2: description.Height >> (int)mip),
                x: x,
                y: y,
                z: z))
        {
            return RejectWaveMip(reason: "source extent, coverage, backing format or mip count");
        }

        var outputs = new TextureSource[levels];

        for (var slot = 0; slot < outputs.Length; slot++)
        {
            var handle = table + (ulong)(slot + 1) * 32;

            if (!TryReadMappingRecord(
                    address: handle,
                    result: out DescriptorToken token)
                || token.Tag != DescriptorTag
                || token.Kind != 19)
            {
                return RejectWaveMip(reason: $"UAV token at slot {slot}");
            }

            DescriptorMetadata? record;

            lock (DescriptorGate)
            {
                _ = DescriptorRecords.TryGetValue(
                    key: token.Id,
                    value: out record);
            }

            // Native table orders outputs from smallest mip to largest (4,3,2,1).
            var level = outputs.Length - slot;

            if (record is not { Kind: 19, Description: { Length: 40 } uav }
                || record.Counter != 0
                || record.Resource != input.Resource
                || record.ResourceGeneration != input.Generation
                || ReadDescriptorUInt32(
                    bytes: uav,
                    offset: 0)
                != 28
                || ReadDescriptorUInt32(
                    bytes: uav,
                    offset: 4)
                != 4
                || ReadDescriptorUInt32(
                    bytes: uav,
                    offset: 8)
                != mip + (uint)level
                || ReadDescriptorUInt32(
                    bytes: uav,
                    offset: 12)
                != 0)
            {
                return RejectWaveMip(
                    reason: $"UAV slot {slot} must select distinct mip {mip + (uint)level} of the input resource");
            }

            outputs[level - 1] = new TextureSource(
                Handle: handle,
                Token: token.Id,
                Kind: token.Kind,
                Resource: input.Resource,
                Generation: input.Generation,
                Description: uav);
        }

        if (resource->Address == 0
            || !ResourceFootprint(
                description: description,
                info: out var footprint)
            || footprint.Size == 0
            || footprint.Size > ulong.MaxValue - resource->Address
            || !TrySnapshotWaveMipBacking(
                resource: resource,
                bytes: footprint.Size,
                backing: out var backing))
        {
            return RejectWaveMip(reason: "physical backing unavailable or self-aliasing");
        }

        state.RetainObject(value: input.Resource);

        var boundary = new WaveMipReductionBoundary(
            Input: input,
            Outputs: outputs,
            ConstantHandle: table + constantOffset,
            SourceMip: mip,
            GroupsX: x,
            GroupsY: y,
            Address: resource->Address,
            Bytes: footprint.Size,
            Backing: backing);

        SealMemoryBoundary(
            self: self,
            state: state,
            write: null,
            wait: null,
            copy: new DeferredCopy(
                Destination: 0,
                Source: 0,
                Size: 0,
                MipReduction: boundary));

        Console.Error.WriteLine(
            value:
            $"[graphics] IRX-GFX-COMPUTE-R{(levels == 3 ? 24 : 23)}: RECORDED wave mip {mip} -> {mip + 1}..{mip + (uint)levels}; groups={x}x{y}.");

        return true;
    }

    private static bool WaveMipBackingMatches(
        ImmutableArray<MappedBackingRun> current,
        ImmutableArray<MappedBackingRun> recorded)
    {
        if (current.IsDefault || recorded.IsDefault)
        {
            return current.IsDefault && recorded.IsDefault;
        }

        return CompareMappedBacking(
                current: current,
                previous: recorded)
            == TextureBackingMatch.Exact;
    }

    private static void ExecuteWaveMipReduction(
        nint queue,
        WaveMipReductionBoundary boundary)
    {
        if (queue == 0
            || !IsTextureSourceCurrent(source: boundary.Input)
            || boundary.Outputs.Any(predicate: output => !IsTextureSourceCurrent(source: output)))
        {
            Environment.FailFast(
                message: "[graphics] R23 wave mip descriptors or generations changed before submission.");
        }

        var resource = (ResourceObject*)boundary.Input.Resource;
        var mip = boundary.SourceMip;
        var levels = boundary.Outputs.Length;

        if (resource->Address != boundary.Address
            || !TrySnapshotWaveMipBacking(
                resource: resource,
                bytes: boundary.Bytes,
                backing: out var current)
            || !WaveMipBackingMatches(
                current: current,
                recorded: boundary.Backing))
        {
            Environment.FailFast(message: "[graphics] R23 wave mip backing changed before submission.");
        }

        Span<byte> bytes = stackalloc byte[WaveMipReductionCompiler.GuestConstantBytes];
        bytes.Clear();

        var width = (uint)Math.Max(
            val1: 1UL,
            val2: resource->Description.Width >> (int)mip);

        var height = Math.Max(
            val1: 1U,
            val2: resource->Description.Height >> (int)mip);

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
                descriptor: out var check)
            || !MatchesConstantDescriptor(
                leftDescriptor: cbv,
                rightDescriptor: check)
            || !WaveMipReductionCompiler.TryReadParameters(
                bytes: bytes,
                width: width,
                height: height,
                singleViewSourceMip: mip))
        {
            RefuseUnavailableProducer(
                family: "WaveMipReduction",
                reason: $"R23 wave mip CBV mismatch: sourceMip={mip}; extent={width}x{height}; "
                + $"first16={Convert.ToHexString(bytes: bytes[..16])}.");

            return;
        }

        if (resource->HostResource == 0
            || !TryReadDecorationProducer(
                resource: boundary.Input.Resource,
                subresource: mip,
                queue: queue,
                diagnostic: out var diagnostic))
        {
            RefuseUnavailableProducer(
                family: "WaveMipReduction",
                reason:
                $"R23 wave mip source coherence refused; mip={mip}; writer=0x{GetColorSubresourceWriter(value: boundary.Input.Resource, subresource: mip):X}; queue=0x{queue:X}.");

            return;
        }

        for (var level = 1U; level <= (uint)levels; level++)
        {
            if (!CheckDecorationDestination(
                    resource: boundary.Input.Resource,
                    subresource: mip + level,
                    queue: queue,
                    diagnostic: out var _))
            {
                RefuseUnavailableProducer(
                    family: "WaveMipReduction",
                    reason: $"R23 wave mip destination coherence refused; mip={mip + level}.");

                return;
            }
        }

        using var utility = AcquireUtilityContext(
            uploadBytes: 0,
            descriptorCount: (uint)levels + 1);

        RecordWaveMipDispatch(
            list: utility.List,
            heapValue: utility.Heap,
            texture: resource->HostResource,
            mip: mip,
            x: boundary.GroupsX,
            y: boundary.GroupsY,
            levels: levels);

        utility.SubmitAndWait(queue: queue);

        PublishWaveMipOutputs(
            queue: queue,
            resource: boundary.Input.Resource,
            sourceMip: mip,
            levels: levels,
            diagnostic: diagnostic);

        Interlocked.Increment(location: ref _dispatches);

        Console.Error.WriteLine(
            value:
            $"[graphics] IRX-GFX-COMPUTE-R{(levels == 3 ? 24 : 23)}: GPU COMPLETED wave mip {mip} -> {mip + 1}..{mip + (uint)levels}; diagnostic={diagnostic}.");
    }

    private static void PublishWaveMipOutputs(
        nint queue,
        nint resource,
        uint sourceMip,
        int levels,
        bool diagnostic)
    {
        for (var level = 1U; level <= (uint)levels; level++)
        {
            var outputMip = sourceMip + level;

            if (diagnostic)
            {
                MarkDecorationDiagnosticWrite(
                    queue: queue,
                    resource: resource,
                    subresource: outputMip);
            }
            else
            {
                PublishCompleteColorMip(
                    queue: queue,
                    resource: resource,
                    mip: outputMip);
            }
        }
    }

    private static void RecordWaveMipDispatch(
        nint list,
        nint heapValue,
        nint texture,
        uint mip,
        uint x,
        uint y,
        int levels = 4)
    {
        const uint shaderRead = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
        const uint unordered = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
        _ = WaveMipReductionCompiler.ConstantOffset(levels: levels);

        var pipeline = (levels == 3
            ? ThreeLevelWaveMipPipeline
            : WaveMipPipeline).Value;

        var heap = (ID3D12DescriptorHeap*)heapValue;
        var cpu = heap->GetCPUDescriptorHandleForHeapStart();
        var stride = _host->GetDescriptorHandleIncrementSize(DescriptorHeapType: 0);

        var srv = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
            Shader4ComponentMapping = 5768
        };

        srv.Anonymous.Texture2D.MostDetailedMip = mip;
        srv.Anonymous.Texture2D.MipLevels = 1;

        _host->CreateShaderResourceView(
            pResource: (ID3D12Resource*)texture,
            pDesc: &srv,
            DestDescriptor: cpu);

        TransitionHostResource(
            list: list,
            resource: texture,
            before: 0,
            after: shaderRead,
            subresource: mip);

        for (var level = 1U; level <= (uint)levels; level++)
        {
            cpu.ptr += stride;

            var uav = new D3D12_UNORDERED_ACCESS_VIEW_DESC
            {
                Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
                ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D
            };

            uav.Anonymous.Texture2D.MipSlice = mip + level;

            _host->CreateUnorderedAccessView(
                pResource: (ID3D12Resource*)texture,
                pCounterResource: null,
                pDesc: &uav,
                DestDescriptor: cpu);

            TransitionHostResource(
                list: list,
                resource: texture,
                before: 0,
                after: unordered,
                subresource: mip + level);
        }

        var commands = (ID3D12GraphicsCommandList*)list;

        commands->SetDescriptorHeaps(
            NumDescriptorHeaps: 1,
            ppDescriptorHeaps: &heap);

        commands->SetComputeRootSignature(pRootSignature: (ID3D12RootSignature*)pipeline.Root);
        commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)pipeline.Pipeline);

        commands->SetComputeRootDescriptorTable(
            RootParameterIndex: 0,
            BaseDescriptor: heap->GetGPUDescriptorHandleForHeapStart());

        commands->Dispatch(
            ThreadGroupCountX: x,
            ThreadGroupCountY: y,
            ThreadGroupCountZ: 1);

        for (var level = 1U; level <= (uint)levels; level++)
        {
            TransitionHostResource(
                list: list,
                resource: texture,
                before: unordered,
                after: 0,
                subresource: mip + level);
        }

        TransitionHostResource(
            list: list,
            resource: texture,
            before: shaderRead,
            after: 0,
            subresource: mip);
    }

    private static (nint Root, nint Pipeline) CreateWaveMipPipeline(
        int levels)
    {
        var feature = new D3D12_FEATURE_DATA_FORMAT_SUPPORT { Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM };

        if ((int)_host->CheckFeatureSupport(
                Feature: D3D12_FEATURE.D3D12_FEATURE_FORMAT_SUPPORT,
                pFeatureSupportData: &feature,
                FeatureSupportDataSize: (uint)sizeof(D3D12_FEATURE_DATA_FORMAT_SUPPORT))
            < 0
            || (feature.Support2 & D3D12_FORMAT_SUPPORT2.D3D12_FORMAT_SUPPORT2_UAV_TYPED_STORE) == 0
            || !SupportsHostTextureAccess(
                format: 28,
                requiredSupport: D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_SAMPLE))
        {
            throw new NotSupportedException(message: "R23 requires RGBA8 sampling and typed UAV stores.");
        }

        var code = CompileHostShader(
                source: WaveMipReductionCompiler.GetHostSource(levels: levels),
                profile: "cs_5_1",
                report: Console.Error)
            ?? throw new InvalidOperationException(message: "R23 wave mip shader compilation failed.");

        var ranges = stackalloc D3D12_DESCRIPTOR_RANGE1[2];

        ranges[0] = new D3D12_DESCRIPTOR_RANGE1
            { RangeType = 0, NumDescriptors = 1, OffsetInDescriptorsFromTableStart = 0 };

        ranges[1] = new D3D12_DESCRIPTOR_RANGE1
        {
            RangeType = (D3D12_DESCRIPTOR_RANGE_TYPE)1, NumDescriptors = (uint)levels,
            OffsetInDescriptorsFromTableStart = 1
        };

        var parameter = new D3D12_ROOT_PARAMETER1 { ParameterType = 0, ShaderVisibility = 0 };

        parameter.Anonymous.DescriptorTable = new D3D12_ROOT_DESCRIPTOR_TABLE1
            { NumDescriptorRanges = 2, pDescriptorRanges = ranges };

        // Native immediate sampler words 00000092 00c00000 14500000 00000000:
        // bilinear XY, clamp, zero bias. A single-mip SRV fixes the sampled LOD.
        var sampler = new D3D12_STATIC_SAMPLER_DESC
        {
            Filter = (D3D12_FILTER)0x14,
            AddressU = (D3D12_TEXTURE_ADDRESS_MODE)3, AddressV = (D3D12_TEXTURE_ADDRESS_MODE)3,
            AddressW = (D3D12_TEXTURE_ADDRESS_MODE)3, MaxAnisotropy = 1,
            ComparisonFunc = (D3D12_COMPARISON_FUNC)1, MinLOD = 0, MaxLOD = 0, ShaderVisibility = 0
        };

        var signature = new D3D12_VERSIONED_ROOT_SIGNATURE_DESC { Version = (D3D_ROOT_SIGNATURE_VERSION)2 };

        signature.Anonymous.Desc_1_1 = new D3D12_ROOT_SIGNATURE_DESC1
        {
            NumParameters = 1, pParameters = &parameter, NumStaticSamplers = 1, pStaticSamplers = &sampler
        };

        nint blob = 0, errors = 0;
        void* root = null;
        void* pipeline = null;

        try
        {
            CheckHostResult(
                resultCode: SerializeWorkbenchRoot(
                    description: &signature,
                    blob: &blob,
                    errors: &errors),
                operation: "R23 root serialization");

            RequireHostObject(
                value: blob,
                name: "R23 root blob");

            var rootBytes = ReadShaderBlob(
                blob: blob,
                limit: 1024 * 1024);

            var rootId = RootSignatureId;
            var pipelineId = PipelineId;

            fixed (byte* data = rootBytes)
            {
                CheckHostResult(
                    resultCode: CreateWorkbenchRootSignature(
                        nodes: 0,
                        data: data,
                        size: (nuint)rootBytes.Length,
                        iid: &rootId,
                        root: &root),
                    operation: "R23 root");

                RequireHostObject(
                    value: (nint)root,
                    name: "R23 root");
            }

            fixed (byte* data = code)
            {
                var description = new D3D12_COMPUTE_PIPELINE_STATE_DESC
                {
                    pRootSignature = (ID3D12RootSignature*)root,
                    CS = new D3D12_SHADER_BYTECODE { pShaderBytecode = data, BytecodeLength = (nuint)code.Length }
                };

                CheckHostResult(
                    resultCode: CreateWorkbenchComputePipeline(
                        description: &description,
                        iid: &pipelineId,
                        pipeline: &pipeline),
                    operation: "R23 PSO");

                RequireHostObject(
                    value: (nint)pipeline,
                    name: "R23 PSO");
            }

            var result = ((nint)root, (nint)pipeline);
            root = pipeline = null;

            return result;
        }
        finally
        {
            ReleaseHostObject(value: (nint)root);
            ReleaseHostObject(value: (nint)pipeline);
            ReleaseHostObject(value: blob);
            ReleaseHostObject(value: errors);
        }
    }
}
