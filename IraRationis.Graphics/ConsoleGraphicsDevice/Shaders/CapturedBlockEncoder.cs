/*
 * @file CapturedBlockEncoder.cs
 * @description Binds and executes supported native BC3 and BC7 texture encoders.
 * @author Damon William
 * @date 2026-12-02
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int BlockEncoderViewBytes = 40;
    private const uint BlockEncoderDefaultMapping = 5768;
    private const uint BlockEncoderSrvKind = 18;
    private const uint BlockEncoderUavKind = 19;
    private const uint WideBlockOutputFormat = (uint)DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_UINT;
    private const uint NarrowBlockOutputFormat = (uint)DXGI_FORMAT.DXGI_FORMAT_R32G32_UINT;

    // This exact program is experimental until console-vs-host comparison is available.
    // Never promote its result to the authoritative writer ledger.
    private static readonly bool EnableCapturedBlockEncoder =
        Environment.GetEnvironmentVariable("IRX_EXPERIMENTAL_BLOCK_ENCODER") == "1";
    // The five admitted identities each retain one verified container, translation and PSO.
    // Repeated dispatches of the same owned container check identity in O(1).
    private static readonly ConcurrentDictionary<string,
        Lazy<(NativeTextureBlockLayout Layout, string Source, byte[] Container)>> BlockEncoderTranslations =
        new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Lazy<(nint Root, nint Pipeline)>>
        BlockEncoderPipelines = new(StringComparer.Ordinal);

    private static long _capturedBlocksCompleted;

    private static bool RejectCapturedBlock(string reason)
    {
        Console.Error.WriteLine($"[graphics] IRX-BLOCK: refused: {reason}.");

        return false;
    }

    private static (NativeTextureBlockLayout Layout, string Source, byte[] Container) TranslateBlockEncoder(string hash,
        byte[] shaderBytes)
    {
        var programs = NativeProgramReader.Read(ShaderContainer.Parse(shaderBytes));

        if (programs.Count != 1)
        {
            throw new NotSupportedException("Block encoder requires one native program.");
        }

        var program = programs[0];

        if (NativeBlockProgramCompiler.IsSupportedContainer(hash))
        {
            if (!NativeBlockProgramCompiler.TryMatch(hash, program, out var nativeLayout))
            {
                throw new NotSupportedException("Native block binding or instruction identity mismatch.");
            }

            return (nativeLayout, LowerBlockEncoderPersistent(hash, program), shaderBytes);
        }

        var encodeBc7 = hash == Bc7BlockEncoderCompiler.ContainerHash;
        var matches = encodeBc7
            ? Bc7BlockEncoderCompiler.Matches(program)
            : Convert.ToHexString(SHA256.HashData(program.Code)) == CapturedBlockEncoderCompiler.NativeHash;

        if (!matches || !NativeTextureBlockLayout.TryRead(program, out var layout))
        {
            throw new NotSupportedException("Block encoder binding or instruction identity mismatch.");
        }

        var source = encodeBc7 ? LowerBlockEncoderPersistent(hash, program) : CapturedBlockEncoderCompiler.HostSource;

        return (layout, source, shaderBytes);
    }

    private static bool TryGetBlockEncoderLayout(string hash, byte[] shaderBytes, out NativeTextureBlockLayout layout)
    {
        layout = default;

        if (hash is not (CapturedBlockEncoderCompiler.ContainerHash or Bc7BlockEncoderCompiler.ContainerHash) &&
            !NativeBlockProgramCompiler.IsSupportedContainer(hash))
        {
            return false;
        }

        try
        {
            if (!BlockEncoderTranslations.TryGetValue(hash, out var translation))
            {
                if (Convert.ToHexString(SHA256.HashData(shaderBytes)) != hash)
                {
                    return false;
                }

                translation = BlockEncoderTranslations.GetOrAdd(hash, static (identity, bytes) =>
                    new Lazy<(NativeTextureBlockLayout Layout, string Source, byte[] Container)>(() =>
                        TranslateBlockEncoder(identity, bytes)), shaderBytes);
            }

            var verified = translation.Value;

            if (!ReferenceEquals(verified.Container, shaderBytes) &&
                !verified.Container.AsSpan().SequenceEqual(shaderBytes))
            {
                return false;
            }

            layout = verified.Layout;

            return true;
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException
                                              or EndOfStreamException)
        {
            return RejectCapturedBlock($"block encoder translation {hash}: {exception.Message}");
        }
    }

    private static (nint Root, nint Pipeline) GetBlockEncoderPipeline(string hash)
    {
        if (!BlockEncoderPipelines.TryGetValue(hash, out var pipeline))
        {
            pipeline = BlockEncoderPipelines.GetOrAdd(hash,
                static identity => new Lazy<(nint Root, nint Pipeline)>(() =>
                {
                    var source = identity == CapturedBlockEncoderCompiler.ContainerHash
                        ? CapturedBlockEncoderCompiler.HostSource
                        : BlockEncoderTranslations[identity].Value.Source;

                    var result = CreateImageComputePipeline(source, GetBlockEncoderOutputFormat(identity));
                    Console.Error.WriteLine($"[graphics] IRX-BLOCK: host PSO created; shader={identity}.");

                    return result;
                }));
        }

        return pipeline.Value;
    }

    private static uint GetBlockEncoderOutputFormat(string hash)
    {
        return NativeBlockProgramCompiler.IsNarrow(hash) ? NarrowBlockOutputFormat : WideBlockOutputFormat;
    }

    // Admission is a view/geometry contract, not a decision about the writer ledger.
    // A one-subresource UAV is legal and uses the existing diagnostic ownership path.
    private static bool TryGetCapturedBlockGeometry(in ResourceDescription source, uint inputMip,
        in ResourceDescription destination, uint outputMip, uint groupsX, uint groupsY,
        out uint width, out uint height, out uint outputWidth, out uint outputHeight, out string reason,
        uint inputFormat = HostTextureViewFormats.Rgba8Srgb, uint outputFormat = WideBlockOutputFormat)
    {
        width = height = outputWidth = outputHeight = 0;
        reason = "resource format, access or layout";

        if (source.DepthOrArraySize != 1 || destination.DepthOrArraySize != 1 ||
            inputFormat is not (HostTextureViewFormats.Rgba8Unorm or HostTextureViewFormats.Rgba8Srgb) ||
            outputFormat is not (WideBlockOutputFormat or NarrowBlockOutputFormat) ||
            destination.Format != outputFormat ||
            source.Layout != 0 || destination.Layout != 0x102 ||
            (source.Flags & 8U) != 0 || (destination.Flags & 6U) != 4U ||
            !HostTextureViewFormats.IsCompatible(source, inputFormat))
        {
            return false;
        }

        reason = "invalid selected mip or texture geometry";

        if (!Texture2DGeometry.TryGetExtent(source, inputMip, out width, out height) ||
            !Texture2DGeometry.TryGetExtent(destination, outputMip, out outputWidth, out outputHeight))
        {
            return false;
        }

        reason = "dispatch coverage";

        if (!CapturedBlockEncoderCompiler.ValidateDispatchCoverage(width, height, outputWidth, outputHeight,
                groupsX, groupsY))
        {
            return false;
        }

        reason = string.Empty;

        return true;
    }

    private static bool TryReadCapturedBlockInputView(byte[]? descriptor, out uint format, out uint mip)
    {
        format = 0;
        mip = 0;

        if (descriptor is not { Length: BlockEncoderViewBytes })
        {
            return false;
        }

        format = ReadDescriptorUInt32(descriptor, 0);
        mip = ReadDescriptorUInt32(descriptor, 16);

        return format is HostTextureViewFormats.Rgba8Unorm or HostTextureViewFormats.Rgba8Srgb &&
               ReadDescriptorUInt32(descriptor, 4) == (uint)D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D &&
               ReadDescriptorUInt32(descriptor, 8) == BlockEncoderDefaultMapping &&
               ReadDescriptorUInt32(descriptor, 20) == 1 &&
               ReadDescriptorUInt32(descriptor, 24) == 0 &&
               ReadDescriptorUInt32(descriptor, 28) == 0;
    }

    private static bool TryRecordCapturedBlockEncoder(nint self, RecordedCommandState state,
        ComputePipelineState metadata, uint x, uint y, uint z, uint flags)
    {
        var encodeBc7 = metadata.Hash == Bc7BlockEncoderCompiler.ContainerHash;
        var nativeHash = NativeBlockProgramCompiler.IsSupportedContainer(metadata.Hash) ? metadata.Hash : null;
        var outputFormat = GetBlockEncoderOutputFormat(metadata.Hash);

        if (!encodeBc7 && !EnableCapturedBlockEncoder)
        {
            return RejectCapturedBlock(
                "exact lowering available; IRX_EXPERIMENTAL_BLOCK_ENCODER=1 required until differential GPU validation");
        }

        if (_host == null || Host(self) == 0 || !CanExecuteDirectCompute(self) || flags != 0 || z != 1 ||
            x is 0 or > 512 || y != x || state.Compute.Signature != metadata.Root || !IsRootSignature(metadata.Root) ||
            state.Compute.Tables.Count != 1 || !state.Compute.Tables.TryGetValue(0, out var table) ||
            table == 0 || table > (ulong)nint.MaxValue - (nativeHash == null ? 96UL : 112UL)
            || state.Compute.Constants.Count != 0 ||
            state.Compute.Views.Count != 0 || state.MemoryBoundaries.Count >= MaximumMemoryOperations)
        {
            return RejectCapturedBlock("dispatch or root-table contract");
        }

        if (Convert.ToHexString(SHA256.HashData(RootSignatureBlob(metadata.Root)))
            != CapturedBlockEncoderCompiler.RootHash ||
            !TryGetBlockEncoderLayout(metadata.Hash, metadata.Shader.Bytes, out var layout))
        {
            return RejectCapturedBlock("container, root or native metadata identity");
        }

        if (!TryGetTextureSource(state, table + layout.InputOffset, out var input) ||
            input is not { Kind: BlockEncoderSrvKind })
        {
            return RejectCapturedBlock($"t71 source unavailable; shader={metadata.Hash}");
        }

        if (!TryReadCapturedBlockInputView(input.Description, out var inputFormat, out var inputMip))
        {
            return RejectCapturedBlock(
                $"t71 view refused; shader={metadata.Hash}; format={inputFormat}; mip={inputMip}");
        }

        if (!SupportsHostTextureAccess(inputFormat, D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_GATHER))
        {
            return RejectCapturedBlock($"host t71 gather unsupported; format={inputFormat}; mip={inputMip}");
        }

        if (!TryReadMappingRecord(table + layout.OutputOffset, out DescriptorToken token) ||
            token.Tag != DescriptorTag || token.Kind != BlockEncoderUavKind)
        {
            return RejectCapturedBlock(
                $"block UAV token unavailable; shader={metadata.Hash}; offset={layout.OutputOffset}");
        }

        if (!TryReadConstantDescriptor(table + layout.ConstantsOffset, CapturedBlockEncoderCompiler.ConstantBytes,
                out var constants) || constants.Size != CapturedBlockEncoderCompiler.ConstantBytes)
        {
            return RejectCapturedBlock(
                $"b5 constant buffer refused; shader={metadata.Hash}; offset={layout.ConstantsOffset}");
        }

        DescriptorMetadata? record;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(token.Id, out record);
        }

        if (record is not { Kind: BlockEncoderUavKind, Description: { Length: BlockEncoderViewBytes } uav } ||
            record.Counter != 0 ||
            !IsResource(record.Resource) || input.Resource == record.Resource
            || ReadDescriptorUInt32(uav, 0) != outputFormat ||
            ReadDescriptorUInt32(uav, 4) != (uint)D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D ||
            ReadDescriptorUInt32(uav, 12) != 0)
        {
            return RejectCapturedBlock($"typed block texture UAV required; format={outputFormat}");
        }

        var source = (ResourceObject*)input.Resource;
        var destination = (ResourceObject*)record.Resource;
        var from = source->Description;
        var to = destination->Description;
        var outputMip = ReadDescriptorUInt32(uav, 8);

        if (source->Generation != input.Generation || destination->Generation != record.ResourceGeneration)
        {
            return RejectCapturedBlock("stale resource generation");
        }

        if (!TryGetCapturedBlockGeometry(from, inputMip, to, outputMip, x, y,
                out var width, out var height, out var outputWidth, out var outputHeight, out var reason,
                inputFormat, outputFormat))
        {
            return RejectCapturedBlock($"{reason}: inputMip={inputMip}; outputMip={outputMip}; " +
                                       $"input={from.Width}x{from.Height}/{from.MipLevels}; output={to.Width}x{to.Height}/{to.MipLevels}; "
                                       +
                                       $"flags=0x{from.Flags:X}/0x{to.Flags:X}; layouts=0x{from.Layout:X}/0x{to.Layout:X}; groups={x}x{y}x{z}");
        }

        if (source->Address == 0 || destination->Address == 0)
        {
            return RejectCapturedBlock(
                $"missing backing address: input=0x{source->Address:X}; output=0x{destination->Address:X}");
        }

        if (!ResourceFootprint(from, out var fromFootprint) || !ResourceFootprint(to, out var toFootprint) ||
            fromFootprint.Size == 0 || toFootprint.Size == 0 ||
            fromFootprint.Size > ulong.MaxValue - source->Address
            || toFootprint.Size > ulong.MaxValue - destination->Address)
        {
            return RejectCapturedBlock($"invalid resource backing extent: inputMip={inputMip}; outputMip={outputMip}");
        }

        if (source->Address < destination->Address + toFootprint.Size &&
            destination->Address < source->Address + fromFootprint.Size)
        {
            return RejectCapturedBlock($"virtual backing overlap: input=0x{source->Address:X}+{fromFootprint.Size}; " +
                                       $"output=0x{destination->Address:X}+{toFootprint.Size}");
        }

        if (!TryProveTextureTransferBacking(source, destination, out var proof, out reason))
        {
            return RejectCapturedBlock($"physical backing: {reason}");
        }

        if (nativeHash == NativeBlockProgramCompiler.OpaqueBc1Container && width < 4)
        {
            return RejectCapturedBlock("opaque BC1 native bounds exclude sub-four-texel extents");
        }

        try
        {
            _ = GetBlockEncoderPipeline(metadata.Hash);
        }
        catch (Exception exception) when (exception is NotSupportedException or InvalidOperationException or
                                              COMException)
        {
            return RejectCapturedBlock($"block encoder PSO {metadata.Hash}: {exception.Message}");
        }

        var output = new TextureSource(table + layout.OutputOffset, token.Id, token.Kind, record.Resource,
            record.ResourceGeneration, record.Description);

        state.RetainObject(input.Resource);
        state.RetainObject(output.Resource);

        var boundary = new CapturedBlockEncoderBoundary(input, output, table + layout.ConstantsOffset, inputMip,
            outputMip,
            x, y, source->Address, destination->Address, proof, encodeBc7, nativeHash, inputFormat, outputFormat);

        SealMemoryBoundary(self, state, null, null, new DeferredCopy(0, 0, 0, BlockEncoder: boundary));
        TraceGraphicsSuccess(
            $"[graphics] IRX-BLOCK: RECORDED {BlockEncoderName(encodeBc7, nativeHash)} {width}x{height} -> {outputWidth}x{outputHeight}; "
            +
            $"inputMip={inputMip}; outputMip={outputMip}; inputFormat={inputFormat}; groups={x}x{y}; backing={reason}.");

        return true;
    }

    private static void ExecuteCapturedBlockEncoder(nint queue, CapturedBlockEncoderBoundary boundary)
    {
        if (queue == 0 || !IsTextureSourceCurrent(boundary.Input) || !IsTextureSourceCurrent(boundary.Output))
        {
            throw new InvalidOperationException("stale block encoder descriptor or generation");
        }

        var source = (ResourceObject*)boundary.Input.Resource;
        var destination = (ResourceObject*)boundary.Output.Resource;

        if (source->Address != boundary.InputAddress || destination->Address != boundary.OutputAddress ||
            (boundary.BackingProof is { } proof && !IsTextureTransferBackingCurrent(source, destination, proof)))
        {
            throw new InvalidOperationException("block encoder backing changed before submission");
        }

        var from = source->Description;
        var to = destination->Description;

        if (!TryGetCapturedBlockGeometry(from, boundary.InputMip, to, boundary.OutputMip,
                boundary.GroupsX, boundary.GroupsY, out var width, out var height, out var outputWidth,
                out var outputHeight, out var reason,
                boundary.InputFormat, boundary.OutputFormat))
        {
            throw new InvalidOperationException($"block encoder geometry changed before submission: {reason}");
        }

        Span<byte> bytes = stackalloc byte[256];
        bytes.Clear();

        var guest = bytes[..CapturedBlockEncoderCompiler.ConstantBytes];

        if (!TryReadConstantDescriptor(boundary.ConstantHandle, guest.Length, out var cbv) || cbv.Size != guest.Length
            ||
            !TryReadGuestMemory(cbv.Address, guest) ||
            !TryReadConstantDescriptor(boundary.ConstantHandle, guest.Length, out var current) ||
            !MatchesConstantDescriptor(cbv, current) ||
            !CapturedBlockEncoderCompiler.ValidateParameters(guest, checked(width), height))
        {
            throw new InvalidOperationException($"block encoder CBV refused; extent={width}x{height}; " +
                                                $"groups={boundary.GroupsX}x{boundary.GroupsY}; bytes={Convert.ToHexString(guest)}");
        }

        if (!CheckDecorationDestination(boundary.Output.Resource, boundary.OutputMip, queue, out _))
        {
            throw new InvalidOperationException("block encoder destination writer coherence refused");
        }

        if (!TryReadDecorationProducer(boundary.Input.Resource, boundary.InputMip, queue, out var diagnosticInput) ||
            source->HostResource == 0)
        {
            if (TryOmitUnavailableProducer("BlockEncoderSource", "source mip has no admitted producer"))
            {
                return;
            }

            throw new InvalidOperationException("block encoder source writer coherence refused");
        }

        CheckHostResult(MaterializeHostResource(boundary.Output.Resource, out var host), "block encoder UINT backing");
        RequireHostObject(host, "block encoder UINT backing");

        if (host == source->HostResource)
        {
            throw new InvalidOperationException("block encoder host alias requires separate resources");
        }

        using var utility = AcquireUtilityContext(256, 2);

        MapPlanarColorUpload(utility.Upload, bytes);
        RecordCapturedBlockDispatch(utility.List, utility.Heap, utility.Upload, source->HostResource, host,
            boundary.InputMip, boundary.OutputMip, boundary.GroupsX, boundary.GroupsY, boundary.EncodeBc7,
            boundary.NativeEncoderHash, boundary.InputFormat, boundary.OutputFormat);

        utility.SubmitAndWait(queue);

        CheckHostResult(_host->GetDeviceRemovedReason(), "IRX block encoder device status");
        var diagnostic = boundary.NativeEncoderHash != null || !boundary.EncodeBc7 || diagnosticInput;

        if (diagnostic)
        {
            MarkDecorationDiagnosticWrite(queue, boundary.Output.Resource, boundary.OutputMip);
        }
        else
        {
            PublishCompleteColorMip(queue, boundary.Output.Resource, boundary.OutputMip);
        }

        Interlocked.Increment(ref _dispatches);

        var count = Interlocked.Increment(ref _capturedBlocksCompleted);

        if (count <= 8 || (count & (count - 1)) == 0)
        {
            Console.Error.WriteLine($"[graphics] IRX-BLOCK: GPU COMPLETED count={count}; " +
                                    $"{width}x{height} -> {outputWidth}x{outputHeight}; inputMip={boundary.InputMip}; "
                                    +
                                    $"outputMip={boundary.OutputMip}; inputFormat={boundary.InputFormat}; " +
                                    $"codec={BlockEncoderName(boundary.EncodeBc7, boundary.NativeEncoderHash)}; diagnostic={diagnostic}.");
        }
    }

    private static string BlockEncoderName(bool encodeBc7, string? nativeHash)
    {
        return nativeHash switch
        {
            NativeBlockProgramCompiler.AlphaBc1Container => "BC1-alpha-native",
            NativeBlockProgramCompiler.OpaqueBc1Container => "BC1-opaque-native",
            NativeBlockProgramCompiler.TwoChannelContainer => "two-channel-native",
            _ => encodeBc7 ? "BC7" : "BC3"
        };
    }

    private static void RecordCapturedBlockDispatch(nint list, nint heapValue, nint upload, nint input, nint output,
        uint inputMip, uint outputMip, uint groupsX, uint groupsY, bool encodeBc7 = false,
        string? nativeHash = null, uint inputFormat = HostTextureViewFormats.Rgba8Srgb,
        uint outputFormat = WideBlockOutputFormat)
    {
        var hash = nativeHash
                   ?? (encodeBc7 ? Bc7BlockEncoderCompiler.ContainerHash : CapturedBlockEncoderCompiler.ContainerHash);
        var pipeline = GetBlockEncoderPipeline(hash);
        var heap = (ID3D12DescriptorHeap*)heapValue;
        var cpu = heap->GetCPUDescriptorHandleForHeapStart();
        var srv = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = (DXGI_FORMAT)inputFormat,
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
            Shader4ComponentMapping = BlockEncoderDefaultMapping
        };
        srv.Anonymous.Texture2D.MostDetailedMip = inputMip;
        srv.Anonymous.Texture2D.MipLevels = 1;

        _host->CreateShaderResourceView((ID3D12Resource*)input, &srv, cpu);
        cpu.ptr += _host->GetDescriptorHandleIncrementSize(0);

        var uav = new D3D12_UNORDERED_ACCESS_VIEW_DESC
        {
            Format = (DXGI_FORMAT)outputFormat,
            ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D
        };

        uav.Anonymous.Texture2D.MipSlice = outputMip;

        _host->CreateUnorderedAccessView((ID3D12Resource*)output, null, &uav, cpu);

        const uint shaderRead = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
        const uint unordered = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS;

        TransitionHostResource(list, input, 0, shaderRead, inputMip);
        TransitionHostResource(list, output, 0, unordered, outputMip);

        var commands = (ID3D12GraphicsCommandList*)list;

        commands->SetDescriptorHeaps(1, &heap);
        commands->SetComputeRootSignature((ID3D12RootSignature*)pipeline.Root);
        commands->SetPipelineState((ID3D12PipelineState*)pipeline.Pipeline);
        commands->SetComputeRootConstantBufferView(0, ((ID3D12Resource*)upload)->GetGPUVirtualAddress());
        commands->SetComputeRootDescriptorTable(1, heap->GetGPUDescriptorHandleForHeapStart());
        commands->Dispatch(groupsX, groupsY, 1);

        TransitionHostResource(list, output, unordered, 0, outputMip);
        TransitionHostResource(list, input, shaderRead, 0, inputMip);
    }

    private static (nint Root, nint Pipeline) CreateImageComputePipeline(string shaderSource, uint outputFormat)
    {
        var feature = new D3D12_FEATURE_DATA_FORMAT_SUPPORT { Format = (DXGI_FORMAT)outputFormat };

        if ((int)_host->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_FORMAT_SUPPORT, &feature,
                (uint)sizeof(D3D12_FEATURE_DATA_FORMAT_SUPPORT)) < 0 ||
            (feature.Support2 & D3D12_FORMAT_SUPPORT2.D3D12_FORMAT_SUPPORT2_UAV_TYPED_STORE) == 0)
        {
            throw new NotSupportedException($"image compute pipeline requires typed stores for format={outputFormat}");
        }

        var code = CompileHostShader(shaderSource, "cs_5_1", Console.Error)
                   ?? throw new InvalidOperationException("block encoder shader compilation failed");
        var parameters = stackalloc D3D12_ROOT_PARAMETER1[2];
        var ranges = stackalloc D3D12_DESCRIPTOR_RANGE1[2];

        ranges[0] = new D3D12_DESCRIPTOR_RANGE1
            { RangeType = 0, NumDescriptors = 1, OffsetInDescriptorsFromTableStart = 0 };
        ranges[1] = new D3D12_DESCRIPTOR_RANGE1
            { RangeType = (D3D12_DESCRIPTOR_RANGE_TYPE)1, NumDescriptors = 1, OffsetInDescriptorsFromTableStart = 1 };
        parameters[0] = new D3D12_ROOT_PARAMETER1
            { ParameterType = (D3D12_ROOT_PARAMETER_TYPE)2, ShaderVisibility = 0 };
        parameters[0].Anonymous.Descriptor = new D3D12_ROOT_DESCRIPTOR1 { ShaderRegister = 0 };
        parameters[1] = new D3D12_ROOT_PARAMETER1 { ParameterType = 0, ShaderVisibility = 0 };
        parameters[1].Anonymous.DescriptorTable = new D3D12_ROOT_DESCRIPTOR_TABLE1
            { NumDescriptorRanges = 2, pDescriptorRanges = ranges };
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
            NumParameters = 2, pParameters = parameters, NumStaticSamplers = 1, pStaticSamplers = &sampler
        };

        nint blob = 0, errors = 0;
        void* root = null;
        void* pipeline = null;

        try
        {
            CheckHostResult(SerializeWorkbenchRoot(&signature, &blob, &errors), "block encoder root serialization");
            RequireHostObject(blob, "block encoder root blob");

            var rootBytes = ReadShaderBlob(blob, 1024 * 1024);
            var rootId = RootSignatureId;
            var pipelineId = PipelineId;

            fixed (byte* data = rootBytes)
            {
                CheckHostResult(CreateWorkbenchRootSignature(0, data, (nuint)rootBytes.Length, &rootId, &root),
                    "block encoder root");
                RequireHostObject((nint)root, "block encoder root");
            }

            fixed (byte* data = code)
            {
                var description = new D3D12_COMPUTE_PIPELINE_STATE_DESC
                {
                    pRootSignature = (ID3D12RootSignature*)root,
                    CS = new D3D12_SHADER_BYTECODE { pShaderBytecode = data, BytecodeLength = (nuint)code.Length }
                };

                // D3D12 accepted a cached image compute PSO that returned encoded RGB through an sRGB view.
                CheckHostResult(CreateWorkbenchComputePipeline(&description, &pipelineId, &pipeline),
                    "image compute PSO");
                RequireHostObject((nint)pipeline, "block encoder PSO");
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
