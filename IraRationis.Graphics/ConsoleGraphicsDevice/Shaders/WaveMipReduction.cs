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
    private static readonly Lazy<(nint Root, nint Pipeline)> WaveMipPipeline = new(() => CreateWaveMipPipeline(4));
    private static readonly Lazy<(nint Root, nint Pipeline)> ThreeLevelWaveMipPipeline =
        new(() => CreateWaveMipPipeline(3));

    private static bool RejectWaveMip(string reason)
    {
        Console.Error.WriteLine($"[graphics] IRX-GFX-COMPUTE-R23: REFUSED wave mip: {reason}.");

        return false;
    }

    private static bool TrySnapshotWaveMipBacking(ResourceObject* resource, ulong bytes,
        out ImmutableArray<MappedBackingRun> backing)
    {
        backing = default;

        if (HasOwnedTextureBacking(resource))
        {
            return true;
        }

        var describe = _describeTextureMappedBackingPair;

        if (describe == null)
        {
            return false;
        }

        var (first, second) = describe(resource->Address, bytes, resource->Address, bytes);

        if (first.Status != "complete" || second.Status != "complete" ||
            !CoversBacking(first.Runs, bytes) || !CoversBacking(second.Runs, bytes) ||
            CompareMappedBacking(first.Runs, second.Runs) !=
            IraRationis.Graphics.Diagnostics.Models.TextureBackingMatch.Exact)
        {
            return false;
        }

        backing = first.Runs;

        return true;
    }

    private static bool TryRecordWaveMipReduction(nint self, RecordedCommandState state, ComputePipelineState metadata,
        uint x, uint y, uint z, uint flags)
    {
        var levels = WaveMipReductionCompiler.GetLevelCount(metadata.Hash);

        if (levels == 0)
        {
            return RejectWaveMip("unknown variant");
        }

        var constantOffset = WaveMipReductionCompiler.ConstantOffset(levels);

        if (_host == null || Host(self) == 0 || !CanExecuteDirectCompute(self) || flags != 0 ||
            state.Compute.Signature != metadata.Root || !IsRootSignature(metadata.Root) ||
            state.Compute.Tables.Count != 1 || !state.Compute.Tables.TryGetValue(0, out var table) ||
            table == 0 || table > (ulong)nint.MaxValue - constantOffset - 32 || state.Compute.Constants.Count != 0 ||
            state.Compute.Views.Count != 0 || state.MemoryBoundaries.Count >= MaximumMemoryOperations)
        {
            return RejectWaveMip("dispatch, root bindings or boundary budget");
        }

        var root = RootSignatureBlob(metadata.Root);

        if (root.Length != 1304 || Convert.ToHexString(SHA256.HashData(root)) != WaveMipRootHash ||
            Convert.ToHexString(SHA256.HashData(metadata.Shader.Bytes)) != metadata.Hash)
        {
            return RejectWaveMip("shader or root identity");
        }

        if (!TryGetTextureSource(state, table, out var input) || input is not { Kind: 18 } ||
            input.Description is not { Length: 40 } srv || ReadDescriptorUInt32(srv, 0) != 28 ||
            ReadDescriptorUInt32(srv, 4) != 4 || ReadDescriptorUInt32(srv, 8) != 5768 ||
            ReadDescriptorUInt32(srv, 20) != 1 || ReadDescriptorUInt32(srv, 24) != 0 ||
            ReadDescriptorUInt32(srv, 28) != 0 ||
            !TryReadConstantDescriptor(table + constantOffset, WaveMipReductionCompiler.GuestConstantBytes, out var cbv)
            ||
            cbv.Size != WaveMipReductionCompiler.GuestConstantBytes)
        {
            return RejectWaveMip("single linear RGBA8 SRV or 96-byte CBV unavailable");
        }

        var resource = (ResourceObject*)input.Resource;
        var description = resource->Description;
        var mip = ReadDescriptorUInt32(srv, 16);

        if (!IsIdentityCopySurface(description) || (description.Flags & 4U) == 0 ||
            HostTextureViewFormats.BackingFormat(description) is not (27 or 28) ||
            mip >= description.MipLevels || description.MipLevels - mip <= (uint)levels ||
            !WaveMipReductionCompiler.TryValidateExtent((uint)Math.Max(1UL, description.Width >> (int)mip),
                Math.Max(1U, description.Height >> (int)mip), x, y, z))
        {
            return RejectWaveMip("source extent, coverage, backing format or mip count");
        }

        var outputs = new TextureSource[levels];

        for (var slot = 0; slot < outputs.Length; slot++)
        {
            var handle = table + (ulong)(slot + 1) * 32;

            if (!TryReadMappingRecord(handle, out DescriptorToken token) || token.Tag != DescriptorTag
                                                                         || token.Kind != 19)
            {
                return RejectWaveMip($"UAV token at slot {slot}");
            }

            DescriptorMetadata? record;

            lock (DescriptorGate)
            {
                _ = DescriptorRecords.TryGetValue(token.Id, out record);
            }

            // Native table orders outputs from smallest mip to largest (4,3,2,1).
            var level = outputs.Length - slot;

            if (record is not { Kind: 19, Description: { Length: 40 } uav } || record.Counter != 0 ||
                record.Resource != input.Resource || record.ResourceGeneration != input.Generation ||
                ReadDescriptorUInt32(uav, 0) != 28 || ReadDescriptorUInt32(uav, 4) != 4 ||
                ReadDescriptorUInt32(uav, 8) != mip + (uint)level || ReadDescriptorUInt32(uav, 12) != 0)
            {
                return RejectWaveMip(
                    $"UAV slot {slot} must select distinct mip {mip + (uint)level} of the input resource");
            }

            outputs[level - 1] = new TextureSource(handle, token.Id, token.Kind, input.Resource, input.Generation, uav);
        }

        if (resource->Address == 0 || !ResourceFootprint(description, out var footprint) || footprint.Size == 0 ||
            footprint.Size > ulong.MaxValue - resource->Address ||
            !TrySnapshotWaveMipBacking(resource, footprint.Size, out var backing))
        {
            return RejectWaveMip("physical backing unavailable or self-aliasing");
        }

        state.RetainObject(input.Resource);
        var boundary = new WaveMipReductionBoundary(input, outputs, table + constantOffset, mip, x, y,
            resource->Address, footprint.Size, backing);
        SealMemoryBoundary(self, state, null, null, new DeferredCopy(0, 0, 0, MipReduction: boundary));
        Console.Error.WriteLine(
            $"[graphics] IRX-GFX-COMPUTE-R{(levels == 3 ? 24 : 23)}: RECORDED wave mip {mip} -> {mip + 1}..{mip + (uint)levels}; groups={x}x{y}.");

        return true;
    }

    private static bool WaveMipBackingMatches(ImmutableArray<MappedBackingRun> current,
        ImmutableArray<MappedBackingRun> recorded)
    {
        if (current.IsDefault || recorded.IsDefault)
        {
            return current.IsDefault && recorded.IsDefault;
        }

        return CompareMappedBacking(current, recorded) ==
               IraRationis.Graphics.Diagnostics.Models.TextureBackingMatch.Exact;
    }

    private static void ExecuteWaveMipReduction(nint queue, WaveMipReductionBoundary boundary)
    {
        if (queue == 0 || !IsTextureSourceCurrent(boundary.Input) ||
            boundary.Outputs.Any(output => !IsTextureSourceCurrent(output)))
        {
            Environment.FailFast("[graphics] R23 wave mip descriptors or generations changed before submission.");
        }

        var resource = (ResourceObject*)boundary.Input.Resource;
        var mip = boundary.SourceMip;
        var levels = boundary.Outputs.Length;

        if (resource->Address != boundary.Address
            || !TrySnapshotWaveMipBacking(resource, boundary.Bytes, out var current) ||
            !WaveMipBackingMatches(current, boundary.Backing))
        {
            Environment.FailFast("[graphics] R23 wave mip backing changed before submission.");
        }

        Span<byte> bytes = stackalloc byte[WaveMipReductionCompiler.GuestConstantBytes];
        bytes.Clear();
        var width = (uint)Math.Max(1UL, resource->Description.Width >> (int)mip);
        var height = Math.Max(1U, resource->Description.Height >> (int)mip);

        if (!TryReadConstantDescriptor(boundary.ConstantHandle, bytes.Length, out var cbv) || cbv.Size != bytes.Length
            ||
            !TryReadGuestMemory(cbv.Address, bytes)
            || !TryReadConstantDescriptor(boundary.ConstantHandle, bytes.Length, out var check) ||
            !MatchesConstantDescriptor(cbv, check)
            || !WaveMipReductionCompiler.TryReadParameters(bytes, width, height, mip))
        {
            RefuseUnavailableProducer("WaveMipReduction", $"R23 wave mip CBV mismatch: sourceMip={mip}; extent={width}x{height}; " +
                                      $"first16={Convert.ToHexString(bytes[..16])}.");

            return;
        }

        if (resource->HostResource == 0
            || !TryReadDecorationProducer(boundary.Input.Resource, mip, queue, out var diagnostic))
        {
            RefuseUnavailableProducer("WaveMipReduction",
                $"R23 wave mip source coherence refused; mip={mip}; writer=0x{GetColorSubresourceWriter(boundary.Input.Resource, mip):X}; queue=0x{queue:X}.");

            return;
        }

        for (var level = 1U; level <= (uint)levels; level++)
        {
            if (!CheckDecorationDestination(boundary.Input.Resource, mip + level, queue, out _))
            {
                RefuseUnavailableProducer("WaveMipReduction", $"R23 wave mip destination coherence refused; mip={mip + level}.");

                return;
            }
        }

        using var utility = AcquireUtilityContext(0, (uint)levels + 1);
        RecordWaveMipDispatch(utility.List, utility.Heap, resource->HostResource, mip, boundary.GroupsX,
            boundary.GroupsY, levels);
        utility.SubmitAndWait(queue);
        PublishWaveMipOutputs(queue, boundary.Input.Resource, mip, levels, diagnostic);

        Interlocked.Increment(ref _dispatches);
        Console.Error.WriteLine(
            $"[graphics] IRX-GFX-COMPUTE-R{(levels == 3 ? 24 : 23)}: GPU COMPLETED wave mip {mip} -> {mip + 1}..{mip + (uint)levels}; diagnostic={diagnostic}.");
    }

    private static void PublishWaveMipOutputs(nint queue, nint resource, uint sourceMip, int levels, bool diagnostic)
    {
        for (var level = 1U; level <= (uint)levels; level++)
        {
            var outputMip = sourceMip + level;

            if (diagnostic)
            {
                MarkDecorationDiagnosticWrite(queue, resource, outputMip);
            }
            else
            {
                PublishCompleteColorMip(queue, resource, outputMip);
            }
        }
    }

    private static void RecordWaveMipDispatch(nint list, nint heapValue, nint texture, uint mip, uint x, uint y,
        int levels = 4)
    {
        const uint shaderRead = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
        const uint unordered = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
        _ = WaveMipReductionCompiler.ConstantOffset(levels);
        var pipeline = (levels == 3 ? ThreeLevelWaveMipPipeline : WaveMipPipeline).Value;
        var heap = (ID3D12DescriptorHeap*)heapValue;
        var cpu = heap->GetCPUDescriptorHandleForHeapStart();
        var stride = _host->GetDescriptorHandleIncrementSize(0);
        var srv = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
            Shader4ComponentMapping = 5768
        };
        srv.Anonymous.Texture2D.MostDetailedMip = mip;
        srv.Anonymous.Texture2D.MipLevels = 1;
        _host->CreateShaderResourceView((ID3D12Resource*)texture, &srv, cpu);
        TransitionHostResource(list, texture, 0, shaderRead, mip);

        for (var level = 1U; level <= (uint)levels; level++)
        {
            cpu.ptr += stride;
            var uav = new D3D12_UNORDERED_ACCESS_VIEW_DESC
            {
                Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
                ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D
            };
            uav.Anonymous.Texture2D.MipSlice = mip + level;
            _host->CreateUnorderedAccessView((ID3D12Resource*)texture, null, &uav, cpu);
            TransitionHostResource(list, texture, 0, unordered, mip + level);
        }

        var commands = (ID3D12GraphicsCommandList*)list;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetComputeRootSignature((ID3D12RootSignature*)pipeline.Root);
        commands->SetPipelineState((ID3D12PipelineState*)pipeline.Pipeline);
        commands->SetComputeRootDescriptorTable(0, heap->GetGPUDescriptorHandleForHeapStart());
        commands->Dispatch(x, y, 1);

        for (var level = 1U; level <= (uint)levels; level++)
        {
            TransitionHostResource(list, texture, unordered, 0, mip + level);
        }

        TransitionHostResource(list, texture, shaderRead, 0, mip);
    }

    private static (nint Root, nint Pipeline) CreateWaveMipPipeline(int levels)
    {
        var feature = new D3D12_FEATURE_DATA_FORMAT_SUPPORT { Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM };

        if ((int)_host->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_FORMAT_SUPPORT, &feature,
                (uint)sizeof(D3D12_FEATURE_DATA_FORMAT_SUPPORT)) < 0 ||
            (feature.Support2 & D3D12_FORMAT_SUPPORT2.D3D12_FORMAT_SUPPORT2_UAV_TYPED_STORE) == 0 ||
            !SupportsHostTextureAccess(28, D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_SAMPLE))
        {
            throw new NotSupportedException("R23 requires RGBA8 sampling and typed UAV stores.");
        }

        var code = CompileHostShader(WaveMipReductionCompiler.GetHostSource(levels), "cs_5_1", Console.Error)
                   ?? throw new InvalidOperationException("R23 wave mip shader compilation failed.");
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
            CheckHostResult(SerializeWorkbenchRoot(&signature, &blob, &errors), "R23 root serialization");
            RequireHostObject(blob, "R23 root blob");
            var rootBytes = ReadShaderBlob(blob, 1024 * 1024);
            var rootId = RootSignatureId;
            var pipelineId = PipelineId;

            fixed (byte* data = rootBytes)
            {
                CheckHostResult(CreateWorkbenchRootSignature(0, data, (nuint)rootBytes.Length, &rootId, &root),
                    "R23 root");
                RequireHostObject((nint)root, "R23 root");
            }

            fixed (byte* data = code)
            {
                var description = new D3D12_COMPUTE_PIPELINE_STATE_DESC
                {
                    pRootSignature = (ID3D12RootSignature*)root,
                    CS = new D3D12_SHADER_BYTECODE { pShaderBytecode = data, BytecodeLength = (nuint)code.Length }
                };
                CheckHostResult(CreateWorkbenchComputePipeline(&description, &pipelineId, &pipeline), "R23 PSO");
                RequireHostObject((nint)pipeline, "R23 PSO");
            }

            var result = ((nint)root, (nint)pipeline);
            root = pipeline = null;

            return result;
        }
        finally
        {
            ReleaseHostObject((nint)root);
            ReleaseHostObject((nint)pipeline);
            ReleaseHostObject(blob);
            ReleaseHostObject(errors);
        }
    }
}
