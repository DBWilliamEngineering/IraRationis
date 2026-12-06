// /*
//  * @file ColorLutCompute.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\ColorLutCompute.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file ColorLutCompute.cs
 * @description Routes supported guest compute programs and executes the color lookup-table pipeline.
 * @author Damon William
 * @date 2026-12-02
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Text;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Diagnostics.Models;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.ColorLut;
using IraRationis.Shaders.Compute;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int ColorLutSmallBytes = 128;

    private const int ColorLutLargeBytes = 2704;

    private const int ColorLutLargeOffset = 256;

    private const int ColorLutUploadBytes = 3072;

    private const uint ColorLutInputFormat = (uint)DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT;

    private const string GuestComputeShaderProfile = "cs_5_1";

    private static readonly Lock ColorLutPipelineGate = new();

    private static readonly Dictionary<(string ContainerHash, uint OutputFormat), byte[]> GuestComputeBytecode = new();

    private static int _colorLutExecutionReported;

    private static bool RejectColorLutDispatch(
        string reason)
    {
        if (ShouldReportGraphicsRefusal(
                counter: ref _computeContractRefusals,
                count: out var count))
        {
            Console.Error.WriteLine(value: $"[graphics] IRX-GFX-COMPUTE-R17: REFUSED: {reason}; observations={count}.");
        }

        return false;
    }

    private static bool TryGetColorLutOutput(
        ulong handle,
        out TextureSource? source)
    {
        source = null;

        if (!TryReadMappingRecord(
                address: handle,
                result: out DescriptorToken token)
            || token.Tag != DescriptorTag
            || token.Kind != 19)
        {
            return false;
        }

        DescriptorMetadata? record;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(
                key: token.Id,
                value: out record);
        }

        if (record is not { Kind: 19 } || record.Counter != 0 || !IsResource(value: record.Resource))
        {
            return false;
        }

        var resource = (ResourceObject*)record.Resource;
        var desc = resource->Description;

        if (resource->Generation != record.ResourceGeneration
            || desc.Dimension != 4
            || desc.MipLevels != 1
            || desc.SampleCount != 1
            || desc.Width is < 33 or > 40
            || desc.Height is < 33 or > 40
            || desc.DepthOrArraySize != 33
            || (desc.Flags & 4U) == 0
            || desc.Format is not (2 or 10 or 11 or 24 or 28))
        {
            Console.Error.WriteLine(
                value:
                $"[graphics] R17 UAV: dimension={desc.Dimension}, size={desc.Width}x{desc.Height}x{desc.DepthOrArraySize}, format={desc.Format}, mips={desc.MipLevels}, flags=0x{desc.Flags:X}.");

            return false;
        }

        if (record.Description is { } bytes
            && (bytes.Length != 40
                || ReadDescriptorUInt32(
                    bytes: bytes,
                    offset: 0)
                != desc.Format
                || ReadDescriptorUInt32(
                    bytes: bytes,
                    offset: 4)
                != 8
                || ReadDescriptorUInt32(
                    bytes: bytes,
                    offset: 8)
                != 0
                || ReadDescriptorUInt32(
                    bytes: bytes,
                    offset: 12)
                != 0
                || (ReadDescriptorUInt32(
                        bytes: bytes,
                        offset: 16)
                    != desc.DepthOrArraySize
                    && ReadDescriptorUInt32(
                        bytes: bytes,
                        offset: 16)
                    != uint.MaxValue)))
        {
            Console.Error.WriteLine(value: "[graphics] R17 UAV view is not the full mip-zero Texture3D.");

            return false;
        }

        source = new TextureSource(
            Handle: handle,
            Token: token.Id,
            Kind: token.Kind,
            Resource: record.Resource,
            Generation: resource->Generation,
            Description: record.Description);

        return true;
    }

    private static bool TryReadConstantDescriptor(
        ulong address,
        int minimum,
        out ConstantDescriptor descriptor)
    {
        return TryReadMappingRecord(
                address: address,
                result: out descriptor)
            && descriptor.Tag == ConstantTag
            && descriptor.Size >= minimum
            && descriptor.Address != 0
            && descriptor.Address <= (ulong)nint.MaxValue - (uint)minimum;
    }

    private static bool MatchesConstantDescriptor(
        ConstantDescriptor leftDescriptor,
        ConstantDescriptor rightDescriptor)
    {
        return leftDescriptor.Tag == rightDescriptor.Tag
            && leftDescriptor.Size == rightDescriptor.Size
            && leftDescriptor.Address == rightDescriptor.Address;
    }

    private static byte[]? SerializeColorLutRoot()
    {
        var parameters = stackalloc D3D12_ROOT_PARAMETER1[3];
        var ranges = stackalloc D3D12_DESCRIPTOR_RANGE1[2];

        for (var index = 0; index < 2; index++)
        {
            parameters[index] = new D3D12_ROOT_PARAMETER1
            {
                ParameterType = (D3D12_ROOT_PARAMETER_TYPE)2,
                ShaderVisibility = 0
            };

            parameters[index].Anonymous.Descriptor = new D3D12_ROOT_DESCRIPTOR1 { ShaderRegister = (uint)index };

            ranges[index] = new D3D12_DESCRIPTOR_RANGE1
            {
                RangeType = (D3D12_DESCRIPTOR_RANGE_TYPE)index,
                NumDescriptors = 1,
                BaseShaderRegister = 0,
                OffsetInDescriptorsFromTableStart = (uint)index
            };
        }

        parameters[2] = new D3D12_ROOT_PARAMETER1
        {
            ParameterType = 0,
            ShaderVisibility = 0
        };

        parameters[2].Anonymous.DescriptorTable = new D3D12_ROOT_DESCRIPTOR_TABLE1
        {
            NumDescriptorRanges = 2,
            pDescriptorRanges = ranges
        };

        var description = new D3D12_VERSIONED_ROOT_SIGNATURE_DESC { Version = (D3D_ROOT_SIGNATURE_VERSION)2 };

        description.Anonymous.Desc_1_1 = new D3D12_ROOT_SIGNATURE_DESC1
        {
            NumParameters = 3,
            pParameters = parameters
        };

        nint blob = 0, errors = 0;

        try
        {
            var resultCode = SerializeWorkbenchRoot(
                description: &description,
                blob: &blob,
                errors: &errors);

            Console.Error.WriteLine(value: $"[graphics] R17 root serialization HRESULT=0x{resultCode:X8}.");

            if (errors != 0)
            {
                Console.Error.WriteLine(
                    value: Encoding
                        .UTF8.GetString(
                            bytes: ReadShaderBlob(
                                blob: errors,
                                limit: 1024 * 1024))
                        .TrimEnd(trimChar: '\0'));
            }

            return resultCode >= 0 && blob != 0
                ? ReadShaderBlob(
                    blob: blob,
                    limit: 1024 * 1024)
                : null;
        }
        finally
        {
            if (errors != 0)
            {
                _ = HostRelease(value: errors);
            }

            if (blob != 0)
            {
                _ = HostRelease(value: blob);
            }
        }
    }

    internal static void VerifyColorTransformHostCompilation(
        TextWriter writer)
    {
        var bytecode = CompileHostShader(
            source: Rdna2ColorLutCompiler.GetHostSource(),
            profile: GuestComputeShaderProfile,
            report: writer);

        if (bytecode is null)
        {
            throw new InvalidOperationException(message: "Color transform host shader compilation failed.");
        }

        writer.WriteLine(value: $"[graphics-probe] Color transform host bytecode verified; bytes={bytecode.Length}.");
    }

    private static bool TryCreateColorLutPipeline(
        ComputePipelineState metadata,
        RecordedCommandState state,
        out nint root,
        out nint pipeline,
        uint curveFormat = 0)
    {
        root = 0;

        pipeline = 0;

        var key = new GuestComputePipelineKey(
            Metadata: metadata,
            CurveFormat: curveFormat);

        if (SharedColorLutPipelines.Acquire(
                metadata: key,
                state: state) is { } shared)
        {
            root = shared.Root;

            pipeline = shared.Pipeline;

            return true;
        }

        var bytecodeKey = (metadata.Hash, curveFormat);
        byte[]? code;

        lock (ColorLutPipelineGate)
        {
            if (!GuestComputeBytecode.TryGetValue(
                    key: bytecodeKey,
                    value: out code))
            {
                try
                {
                    var hlsl = curveFormat == 0
                        ? Rdna2ColorLutCompiler.Translate(shader: metadata.Shader.Bytes)
                        : CurveLutCompiler.Translate(
                            shader: metadata.Shader.Bytes,
                            format: curveFormat);

                    Console.Error.WriteLine(
                        value:
                        $"[graphics] guest compute compiler: shader={metadata.Hash[..16]}; format={curveFormat}; "
                        + $"preparing {GuestComputeShaderProfile}.");

                    code = CompileHostShader(
                        source: hlsl,
                        profile: GuestComputeShaderProfile,
                        report: Console.Error);

                    if (code != null)
                    {
                        GuestComputeBytecode.Add(
                            key: bytecodeKey,
                            value: code);
                    }
                }
                catch (Exception exception)
                {
                    return RejectColorLutDispatch(
                        reason: $"compute translation failed: {exception.GetType().Name}: {exception.Message}");
                }
            }
        }

        if (code == null || SerializeColorLutRoot() is not { } rootBytes)
        {
            return false;
        }

        void* nativeRoot = null, nativePipeline = null;

        try
        {
            var rootId = RootSignatureId;

            fixed (byte* bytes = rootBytes)
            {
                var resultCode =
                    CreateWorkbenchRootSignature(
                        nodes: 0,
                        data: bytes,
                        size: (nuint)rootBytes.Length,
                        iid: &rootId,
                        root: &nativeRoot);

                if (resultCode < 0 || nativeRoot == null)
                {
                    return RejectColorLutDispatch(reason: $"CreateRootSignature HRESULT=0x{resultCode:X8}");
                }
            }

            var pipelineId = PipelineId;

            fixed (byte* bytes = code)
            {
                var desc = new D3D12_COMPUTE_PIPELINE_STATE_DESC
                {
                    pRootSignature = (ID3D12RootSignature*)nativeRoot,
                    CS = new D3D12_SHADER_BYTECODE { pShaderBytecode = bytes, BytecodeLength = (nuint)code.Length }
                };

                var resultCode = CreateWorkbenchComputePipeline(
                    description: &desc,
                    iid: &pipelineId,
                    pipeline: &nativePipeline);

                if (resultCode < 0 || nativePipeline == null)
                {
                    return RejectColorLutDispatch(reason: $"CreateComputePipelineState HRESULT=0x{resultCode:X8}");
                }
            }

            root = (nint)nativeRoot;

            pipeline = (nint)nativePipeline;

            state.HostViews.Add(item: root);

            nativeRoot = null;

            state.HostViews.Add(item: pipeline);

            nativePipeline = null;

            SharedColorLutPipelines.Publish(
                metadata: key,
                value: new ColorLutPipeline(
                    Root: root,
                    Pipeline: pipeline));

            return true;
        }
        finally
        {
            if (nativePipeline != null)
            {
                _ = HostRelease(value: (nint)nativePipeline);
            }

            if (nativeRoot != null)
            {
                _ = HostRelease(value: (nint)nativeRoot);
            }
        }
    }

    private static bool TryRecordColorLutCompute(
        nint self,
        uint coordinateX,
        uint coordinateY,
        uint coordinateZ,
        uint flags = 0)
    {
        using var stageTiming = BeginTiming(stage: GraphicsStage.RecordCompute);

        var state = StateFor(self: self);

        ComputePipelineState? metadata;

        lock (PipelineGate)
        {
            _ = ComputePipelines.TryGetValue(
                key: state.Pipeline,
                value: out metadata);
        }

        if (Interlocked.Exchange(
                location1: ref _colorLutExecutionReported,
                value: 1)
            == 0)
        {
            Console.Error.WriteLine(
                value: "[graphics] IRX-GFX-COMPUTE-R17.4: ordinary and placed SRV compute execution path active.");
        }

        if (metadata == null)
        {
            return RejectColorLutDispatch(reason: $"no compute metadata for bound pipeline 0x{state.Pipeline:X}");
        }

        if (RegionSampleCompiler.IsSupportedContainer(identity: metadata.Hash))
        {
            return TryRecordRegionSample(
                self: self,
                state: state,
                metadata: metadata,
                x: coordinateX,
                y: coordinateY,
                z: coordinateZ,
                flags: flags);
        }

        if (IsIdentityImageCopyShader(shader: metadata.Shader))
        {
            return TryRecordDecorationCopy(
                self: self,
                state: state,
                metadata: metadata,
                x: coordinateX,
                y: coordinateY,
                z: coordinateZ,
                flags: flags);
        }

        if (metadata.Hash == DecorationDilationContainerHash
            && StencilMaskedDilationCompiler.Matches(container: metadata.Shader.Bytes))
        {
            return TryRecordDecorationDilation(
                self: self,
                state: state,
                metadata: metadata,
                x: coordinateX,
                y: coordinateY,
                z: coordinateZ,
                flags: flags);
        }

        if (metadata.Hash is CapturedBlockEncoderCompiler.ContainerHash or Bc7BlockEncoderCompiler.ContainerHash
            || NativeBlockProgramCompiler.IsSupportedContainer(hash: metadata.Hash))
        {
            return TryRecordCapturedBlockEncoder(
                self: self,
                state: state,
                metadata: metadata,
                x: coordinateX,
                y: coordinateY,
                z: coordinateZ,
                flags: flags);
        }

        if (WaveMipReductionCompiler.GetLevelCount(hash: metadata.Hash) != 0)
        {
            return TryRecordWaveMipReduction(
                self: self,
                state: state,
                metadata: metadata,
                x: coordinateX,
                y: coordinateY,
                z: coordinateZ,
                flags: flags);
        }

        if (CurveLutCompiler.SegmentCount(hash: metadata.Hash) != 0)
        {
            return TryRecordCurveLutCompute(
                self: self,
                state: state,
                metadata: metadata,
                x: coordinateX,
                y: coordinateY,
                z: coordinateZ,
                flags: flags);
        }

        if (RawBufferCoalescingCompiler.IsSupportedContainer(hash: metadata.Hash))
        {
            return TryRecordRawBufferCoalescing(
                list: self,
                state: state,
                pipeline: metadata,
                groupsX: coordinateX,
                groupsY: coordinateY,
                groupsZ: coordinateZ,
                flags: flags);
        }

        if (HeapCompactionProgram.IsSupportedContainer(hash: metadata.Hash))
        {
            return TryRecordHeapCompaction(
                list: self,
                state: state,
                pipeline: metadata,
                groupsX: coordinateX,
                groupsY: coordinateY,
                groupsZ: coordinateZ,
                flags: flags);
        }

        if (HeapRelocationProgram.IsSupportedContainer(hash: metadata.Hash))
        {
            return TryRecordHeapRelocation(
                list: self,
                state: state,
                pipeline: metadata,
                groupsX: coordinateX,
                groupsY: coordinateY,
                groupsZ: coordinateZ,
                flags: flags);
        }

        if (metadata.Hash != Rdna2ColorLutCompiler.ContainerHash)
        {
            if (TryRecordNativeBufferStore(
                    list: self,
                    state: state,
                    pipeline: metadata,
                    groupsX: coordinateX,
                    groupsY: coordinateY,
                    groupsZ: coordinateZ,
                    flags: flags,
                    recognized: out var recognizedStore))
            {
                return true;
            }

            if (recognizedStore)
            {
                // A known program with invalid live state is not an unknown shader.
                return false;
            }

            if (TryRecordNativeBufferInitialization(
                    self: self,
                    state: state,
                    metadata: metadata,
                    x: coordinateX,
                    y: coordinateY,
                    z: coordinateZ,
                    flags: flags))
            {
                return true;
            }

            if (ShouldReportGraphicsRefusal(
                    counter: ref metadata.Shader.UnsupportedComputeDispatches,
                    count: out var refused))
            {
                Console.Error.WriteLine(
                    value: $"[graphics] IRX-GFX-COMPUTE-R17: REFUSED: unsupported compute SHA256={metadata.Hash}; "
                    + $"groups={coordinateX}x{coordinateY}x{coordinateZ}; flags=0x{flags:X}; observations={refused}.");
            }

            return false;
        }

        if (_host == null
            || Host(value: self) == 0
            || !CanExecuteDirectCompute(list: self)
            || coordinateX != 5
            || coordinateY != 5
            || coordinateZ != 33
            || flags != 0
            || state.Compute.Signature != metadata.Root
            || !IsRootSignature(value: metadata.Root)
            || RootSignatureBlob(value: metadata.Root)
                .Length
            != 7600
            || state.Compute.Tables.Count != 2
            || !state.Compute.Tables.ContainsKey(key: 0)
            || !state.Compute.Tables.TryGetValue(
                key: 1,
                value: out var table)
            || table == 0
            || table > (ulong)nint.MaxValue - 112
            || state.Compute.Constants.Count != 0
            || state.Compute.Views.Count != 0
            || state.MemoryBoundaries.Count >= MaximumMemoryOperations
            || state.HostViews.Count > MaximumCommandHostViews - 2)
        {
            Console.Error.WriteLine(
                value: $"[graphics] IRX-GFX-COMPUTE-R17.4: groups={coordinateX}x{coordinateY}x{coordinateZ}; "
                + $"flags=0x{flags:X}; listType={*(uint*)(self + 0x10)}; "
                + $"rootMatches={state.Compute.Signature == metadata.Root}; "
                + $"tables={state.Compute.Tables.Count}; "
                + $"constants={state.Compute.Constants.Count}; "
                + $"views={state.Compute.Views.Count}; "
                + $"boundaries={state.MemoryBoundaries.Count}; "
                + $"hostViews={state.HostViews.Count}.");

            return RejectColorLutDispatch(reason: "dispatch or root contract differs from the translated program");
        }

        // Use the shared resolver for both ordinary and placed SRVs. A placed
        // view is normalized to the same owned resource/view representation.
        if (!TryGetTextureSource(
                state: state,
                handle: table,
                source: out var input)
            || input == null)
        {
            WriteTextureTableEvidence(
                report: Console.Error,
                table: table);

            return RejectColorLutDispatch(reason: "slot 1 input SRV could not be resolved (ordinary or placed)");
        }

        if (!TryGetTextureView(
                source: input,
                viewFormat: out var inputFormat))
        {
            WriteTextureTableEvidence(
                report: Console.Error,
                table: table);

            return RejectColorLutDispatch(
                reason: $"slot 1 input SRV kind={input.Kind} is not a supported Texture2D view");
        }

        if (!TryGetColorLutOutput(
                handle: table + 32,
                source: out var output)
            || output == null)
        {
            return RejectColorLutDispatch(reason: "slot 1 offset 32 is not a supported full Texture3D UAV");
        }

        if (!TryReadConstantDescriptor(
                address: table + 64,
                minimum: ColorLutSmallBytes,
                descriptor: out var _)
            || !TryReadConstantDescriptor(
                address: table + 96,
                minimum: ColorLutLargeBytes,
                descriptor: out var _))
        {
            return RejectColorLutDispatch(reason: "slot 1 constant-buffer tokens are missing or undersized");
        }

        TraceGraphicsSuccess(
            message:
            $"[graphics] IRX-GFX-COMPUTE-R17.4: resolved {(input.Kind == 70 ? "placed" : "ordinary")} SRV; kind={input.Kind}, descriptor={input.Token}.");

        var inputResource = (ResourceObject*)input.Resource;
        var outputResource = (ResourceObject*)output.Resource;
        var inputDesc = inputResource->Description;
        var outputDesc = outputResource->Description;

        TraceGraphicsSuccess(
            message:
            $"[graphics] R17 SRV: size={inputDesc.Width}x{inputDesc.Height}, format={inputFormat}, layout=0x{inputDesc.Layout:X}, flags=0x{inputDesc.Flags:X}.");

        TraceGraphicsSuccess(
            message:
            $"[graphics] R17 UAV: size={outputDesc.Width}x{outputDesc.Height}x{outputDesc.DepthOrArraySize}, format={outputDesc.Format}, layout=0x{outputDesc.Layout:X}.");

        if (input.Resource == output.Resource
            || !ResourceFootprint(
                description: inputDesc,
                info: out var inputExtent)
            || !ResourceFootprint(
                description: outputDesc,
                info: out var outputExtent)
            || inputResource->Address == 0
            || outputResource->Address == 0
            || inputExtent.Size > ulong.MaxValue - inputResource->Address
            || outputExtent.Size > ulong.MaxValue - outputResource->Address
            || (inputResource->Address < outputResource->Address + outputExtent.Size
                && outputResource->Address < inputResource->Address + inputExtent.Size))
        {
            return RejectColorLutDispatch(reason: "invalid or overlapping source/output texture extent");
        }

        state.RetainObject(value: input.Resource);

        state.RetainObject(value: output.Resource);

        if (MaterializeHostResource(
                value: input.Resource,
                host: out var inputHost)
            < 0
            || inputHost == 0
            || MaterializeHostResource(
                value: output.Resource,
                host: out var outputHost)
            < 0
            || outputHost == 0
            || inputHost == outputHost
            || !TryCreateColorLutPipeline(
                metadata: metadata,
                state: state,
                root: out var root,
                pipeline: out var pipeline))
        {
            return RejectColorLutDispatch(reason: "native resources or compute pipeline unavailable");
        }

        // No guest reads occur until the earlier host segment and its memory operations complete.
        SealMemoryBoundary(
            self: self,
            state: state,
            write: null,
            wait: null,
            compute: new ColorLutComputeBoundary(
                Input: input,
                Output: output,
                Table: table,
                InputHost: inputHost,
                OutputHost: outputHost,
                Root: root,
                Pipeline: pipeline));

        TraceGraphicsSuccess(
            message: "[graphics] IRX-GFX-COMPUTE-R17: RECORDED 5x5x33 color transform dispatch; awaiting submission.");

        return true;
    }

    private static bool IsColorLutCpuTextureShape(
        in ResourceDescription description)
    {
        return description.Format == ColorLutInputFormat
            && description.Dimension == 3
            && description.Width == 2
            && description.Height == 2
            && description.DepthOrArraySize == 1
            && description.MipLevels == 1
            && description.SampleCount == 1
            && description.SampleQuality == 0
            && description.Layout == 0x102
            && (description.Flags & 0xFU) == 4;
    }

    private static bool IsCpuBackedColorLutInput(
        TextureSource input,
        uint viewFormat)
    {
        return GetColorLutCpuInputRejection(
                input: input,
                viewFormat: viewFormat)
            == null;
    }

    private static string? GetColorLutCpuInputRejection(
        TextureSource input,
        uint viewFormat)
    {
        var resource = (ResourceObject*)input.Resource;
        var description = resource->Description;

        if (input.Kind != 18
            || viewFormat != ColorLutInputFormat
            || !IsColorLutCpuTextureShape(description: description)
            || !ResourceFootprint(
                description: description,
                info: out var extent))
        {
            return "input is not an ordinary 2x2 RGBA32_FLOAT LUT texture";
        }

        lock (GpuWritableBackingGate)
        {
            return GetColorLutBackingRejection(
                address: resource->Address,
                bytes: extent.Size);
        }
    }

    private static string? GetColorLutBackingRejection(
        ulong address,
        ulong bytes)
    {
        const uint committedMemory = 0x1000;
        const uint privateMemory = 0x20000;
        const uint pageGuard = 0x100;

        if (address == 0 || address > (ulong)nint.MaxValue || bytes == 0 || bytes > (ulong)nint.MaxValue - address)
        {
            return "invalid backing extent";
        }

        DescriptorMemoryInformation memory = default;
        var infoBytes = (nuint)sizeof(DescriptorMemoryInformation);

        if (QueryDescriptorMemory(
                address: (nint)address,
                information: &memory,
                length: infoBytes)
            != infoBytes)
        {
            return "backing memory type unavailable";
        }

        if (memory.Type != privateMemory || memory.State != committedMemory)
        {
            return $"backing is not committed private memory (type=0x{memory.Type:X}, state=0x{memory.State:X})";
        }

        var regionStart = (ulong)memory.BaseAddress;
        var regionBytes = (ulong)memory.RegionSize;

        if (address < regionStart
            || address - regionStart >= regionBytes
            || bytes > regionBytes - (address - regionStart)
            || (memory.Protect & pageGuard) != 0
            || (memory.Protect & 0xFF) is not (2 or 4 or 8 or 0x20 or 0x40 or 0x80))
        {
            return $"backing exceeds its readable private region (protection=0x{memory.Protect:X})";
        }

        if (_gpuWritableBackingHistoryIncomplete)
        {
            return "GPU-writable backing history is incomplete";
        }

        return HasGpuWritableBackingOverlap(
            address: address,
            bytes: bytes)
            ? "backing overlaps a GPU-writable allocation"
            : null;
    }

    private static bool TryReadColorLutInputBacking(
        ResourceObject* resource,
        Span<byte> source)
    {
        string? rejection;

        lock (GpuWritableBackingGate)
        {
            rejection = IsColorLutCpuTextureShape(description: resource->Description)
                && (ulong)source.Length <= resource->HostCharge
                    ? GetColorLutBackingRejection(
                        address: resource->Address,
                        bytes: resource->HostCharge)
                    : "resource shape or extent is invalid for snapshot";

            if (rejection == null)
            {
                return TryReadGuestMemory(
                    address: resource->Address,
                    destination: source);
            }
        }

        Console.Error.WriteLine(
            value: $"[graphics] Color LUT CPU input refused at 0x{resource->Address:X}: {rejection}.");

        return false;
    }

    private static void ExecuteColorLutCompute(
        nint queue,
        ColorLutComputeBoundary boundary,
        OrderedTextureUploads? ordered)
    {
        using var stageTiming = BeginTiming(stage: GraphicsStage.ExecuteCompute);

        if (boundary.CurveFormat != 0)
        {
            ExecuteCurveLutCompute(
                queue: queue,
                boundary: boundary,
                ordered: ordered);

            return;
        }

        if (!IsTextureSourceCurrent(source: boundary.Input)
            || !IsTextureSourceCurrent(source: boundary.Output)
            || !TryReadConstantDescriptor(
                address: boundary.Table + 64,
                minimum: ColorLutSmallBytes,
                descriptor: out var small)
            || !TryReadConstantDescriptor(
                address: boundary.Table + 96,
                minimum: ColorLutLargeBytes,
                descriptor: out var large))
        {
            throw new InvalidOperationException(message: "R17 descriptors changed before submission.");
        }

        var snapshot = new byte[ColorLutUploadBytes];

        if (!TryReadGuestMemory(
                address: small.Address,
                destination: snapshot.AsSpan(
                    start: 0,
                    length: ColorLutSmallBytes))
            || !TryReadGuestMemory(
                address: large.Address,
                destination: snapshot.AsSpan(
                    start: ColorLutLargeOffset,
                    length: ColorLutLargeBytes))
            || !TryReadConstantDescriptor(
                address: boundary.Table + 64,
                minimum: ColorLutSmallBytes,
                descriptor: out var smallCheck)
            || !TryReadConstantDescriptor(
                address: boundary.Table + 96,
                minimum: ColorLutLargeBytes,
                descriptor: out var largeCheck)
            || !MatchesConstantDescriptor(
                leftDescriptor: small,
                rightDescriptor: smallCheck)
            || !MatchesConstantDescriptor(
                leftDescriptor: large,
                rightDescriptor: largeCheck))
        {
            throw new InvalidOperationException(
                message: "R17 constant-buffer snapshot unavailable or descriptor changed.");
        }

        // The native scalar branch only reads the texture when this word is nonzero.
        var readsTexture = ReadDescriptorUInt32(
                bytes: snapshot,
                offset: 0)
            != 0;

        var writer = GetResourceWriterQueue(resource: boundary.Input.Resource);

        if (readsTexture && writer != 0 && writer != queue)
        {
            RefuseUnavailableProducer(
                family: "ColorLut",
                reason: "R17 input texture was GPU-written on another queue.");

            return;
        }

        if (readsTexture && writer == 0)
        {
            var cpuInputRejection = TryGetTextureView(
                source: boundary.Input,
                viewFormat: out var inputFormat)
                ? GetColorLutCpuInputRejection(
                    input: boundary.Input,
                    viewFormat: inputFormat)
                : "invalid input view";

            var allowUnorderedAccess = cpuInputRejection == null;

            if (!UploadTextureTexture(
                    queue: queue,
                    guest: boundary.Input.Resource,
                    host: boundary.InputHost,
                    failure: out var _,
                    allowUnorderedAccess: allowUnorderedAccess))
            {
                var address = ((ResourceObject*)boundary.Input.Resource)->Address;

                RefuseUnavailableProducer(
                    family: "ColorLut",
                    reason: $"R17 input texture coherence unavailable for descriptor {boundary.Input.Token}; "
                    + $"kind={boundary.Input.Kind}; address=0x{address:X}; "
                    + $"cpuLutInput={cpuInputRejection ?? "eligible before upload"}.");

                return;
            }

            if (allowUnorderedAccess)
            {
                TraceGraphicsSuccess(message: "[graphics] R17 color LUT uploaded CPU-backed 2x2 RGBA32_FLOAT input.");
            }
        }

        var outputWriter = GetResourceWriterQueue(resource: boundary.Output.Resource);

        if (outputWriter != 0 && outputWriter != queue)
        {
            RefuseUnavailableProducer(
                family: "ColorLut",
                reason: "R17 output was GPU-written on another queue.");

            return;
        }

        if (outputWriter != queue || (writer != 0 && writer != queue))
        {
            ordered = null;
        }

        const string completedMessage =
            "[graphics] IRX-GFX-COMPUTE-R17: GPU COMPLETED 3D color transform (UAV content not numerically verified).";

        var utility = AcquireUtilityContext(
            uploadBytes: ColorLutUploadBytes,
            descriptorCount: 2,
            versioned: true);

        var transferred = false;

        try
        {
            utility.PrepareVersionedUpload(data: snapshot);

            RecordColorLutDispatch(
                utility: utility,
                boundary: boundary,
                readsTexture: readsTexture);

            transferred = SubmitLutDispatch(
                queue: queue,
                ordered: ordered,
                utility: utility,
                completionMessage: completedMessage);

            ReportUtilityExecution();

            MarkGpuWrite(
                resource: boundary.Output.Resource,
                queue: queue);

            Interlocked.Increment(location: ref _dispatches);

            if (!transferred)
            {
                TraceGraphicsSuccess(message: completedMessage);
            }
        }
        finally
        {
            if (!transferred)
            {
                utility.Dispose();
            }
        }
    }

    private static void RecordColorLutDispatch(
        UtilityContext utility,
        ColorLutComputeBoundary boundary,
        bool readsTexture)
    {
        var upload = utility.Upload;
        var heap = utility.Heap;
        var list = utility.List;

        var nativeHeap = (ID3D12DescriptorHeap*)heap;
        var cpu = nativeHeap->GetCPUDescriptorHandleForHeapStart();
        var gpu = nativeHeap->GetGPUDescriptorHandleForHeapStart();
        var increment = _host->GetDescriptorHandleIncrementSize(DescriptorHeapType: 0);
        var cbv = ((ID3D12Resource*)upload)->GetGPUVirtualAddress();

        if (cpu.ptr == 0 || gpu.ptr == 0 || increment == 0 || cbv == 0 || (cbv & 255UL) != 0)
        {
            throw new InvalidOperationException(message: "R17 invalid host binding address.");
        }

        WriteHostTextureShaderView(
            source: boundary.Input,
            host: boundary.InputHost,
            handle: cpu);

        cpu.ptr += increment;

        fixed (byte* outputView = boundary.Output.Description)
        {
            _host->CreateUnorderedAccessView(
                pResource: (ID3D12Resource*)boundary.OutputHost,
                pCounterResource: null,
                pDesc: (D3D12_UNORDERED_ACCESS_VIEW_DESC*)outputView,
                DestDescriptor: cpu);
        }

        TransitionHostResource(
            list: list,
            resource: boundary.InputHost,
            before: 0,
            after: 0x40);

        TransitionHostResource(
            list: list,
            resource: boundary.OutputHost,
            before: 0,
            after: 8);

        var commands = (ID3D12GraphicsCommandList*)list;

        commands->SetDescriptorHeaps(
            NumDescriptorHeaps: 1,
            ppDescriptorHeaps: &nativeHeap);

        commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)boundary.Pipeline);
        commands->SetComputeRootSignature(pRootSignature: (ID3D12RootSignature*)boundary.Root);

        commands->SetComputeRootConstantBufferView(
            RootParameterIndex: 0,
            BufferLocation: cbv);

        commands->SetComputeRootConstantBufferView(
            RootParameterIndex: 1,
            BufferLocation: cbv + ColorLutLargeOffset);

        commands->SetComputeRootDescriptorTable(
            RootParameterIndex: 2,
            BaseDescriptor: gpu);

        TraceGraphicsSuccess(
            message: $"[graphics] IRX-GFX-COMPUTE-R17: BOUND 2 CBVs, SRV, UAV; readsTexture={readsTexture}.");

        commands->Dispatch(
            ThreadGroupCountX: 5,
            ThreadGroupCountY: 5,
            ThreadGroupCountZ: 33);

        TransitionHostResource(
            list: list,
            resource: boundary.OutputHost,
            before: 8,
            after: 0);

        TransitionHostResource(
            list: list,
            resource: boundary.InputHost,
            before: 0x40,
            after: 0);
    }
}
