// /*
//  * @file CapturedBlockEncoder.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\CapturedBlockEncoder.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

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
        Environment.GetEnvironmentVariable(variable: "IRX_EXPERIMENTAL_BLOCK_ENCODER") == "1";

    // The five admitted identities each retain one verified container, translation and PSO.
    // Repeated dispatches of the same owned container check identity in O(1).
    private static readonly ConcurrentDictionary<string,
        Lazy<(NativeTextureBlockLayout Layout, string Source, byte[] Container)>> BlockEncoderTranslations =
        new(comparer: StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Lazy<(nint Root, nint Pipeline)>>
        BlockEncoderPipelines = new(comparer: StringComparer.Ordinal);

    private static long _capturedBlocksCompleted;

    private static bool RejectCapturedBlock(
        string reason)
    {
        Console.Error.WriteLine(value: $"[graphics] IRX-BLOCK: refused: {reason}.");

        return false;
    }

    private static (NativeTextureBlockLayout Layout, string Source, byte[] Container) TranslateBlockEncoder(
        string hash,
        byte[] shaderBytes)
    {
        var programs = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: shaderBytes));

        if (programs.Count != 1)
        {
            throw new NotSupportedException(message: "Block encoder requires one native program.");
        }

        var program = programs[index: 0];

        if (NativeBlockProgramCompiler.IsSupportedContainer(hash: hash))
        {
            if (!NativeBlockProgramCompiler.TryMatch(
                    containerHash: hash,
                    program: program,
                    layout: out var nativeLayout))
            {
                throw new NotSupportedException(message: "Native block binding or instruction identity mismatch.");
            }

            return (nativeLayout, LowerBlockEncoderPersistent(
                identity: hash,
                program: program), shaderBytes);
        }

        var encodeBc7 = hash == Bc7BlockEncoderCompiler.ContainerHash;

        var matches = encodeBc7
            ? Bc7BlockEncoderCompiler.Matches(program: program)
            : Convert.ToHexString(inArray: SHA256.HashData(source: program.Code))
            == CapturedBlockEncoderCompiler.NativeHash;

        if (!matches
            || !NativeTextureBlockLayout.TryRead(
                program: program,
                layout: out var layout))
        {
            throw new NotSupportedException(message: "Block encoder binding or instruction identity mismatch.");
        }

        var source = encodeBc7
            ? LowerBlockEncoderPersistent(
                identity: hash,
                program: program)
            : CapturedBlockEncoderCompiler.HostSource;

        return (layout, source, shaderBytes);
    }

    private static bool TryGetBlockEncoderLayout(
        string hash,
        byte[] shaderBytes,
        out NativeTextureBlockLayout layout)
    {
        layout = default(NativeTextureBlockLayout);

        if (hash is not (CapturedBlockEncoderCompiler.ContainerHash or Bc7BlockEncoderCompiler.ContainerHash)
            && !NativeBlockProgramCompiler.IsSupportedContainer(hash: hash))
        {
            return false;
        }

        try
        {
            if (!BlockEncoderTranslations.TryGetValue(
                    key: hash,
                    value: out var translation))
            {
                if (Convert.ToHexString(inArray: SHA256.HashData(source: shaderBytes)) != hash)
                {
                    return false;
                }

                translation = BlockEncoderTranslations.GetOrAdd(
                    key: hash,
                    valueFactory: static (identity, bytes) =>
                        new Lazy<(NativeTextureBlockLayout Layout, string Source, byte[] Container)>(
                            valueFactory: () =>
                                TranslateBlockEncoder(
                                    hash: identity,
                                    shaderBytes: bytes)),
                    factoryArgument: shaderBytes);
            }

            var verified = translation.Value;

            if (!ReferenceEquals(
                    objA: verified.Container,
                    objB: shaderBytes)
                && !verified
                    .Container.AsSpan()
                    .SequenceEqual(other: shaderBytes))
            {
                return false;
            }

            layout = verified.Layout;

            return true;
        }
        catch (Exception exception) when (exception is InvalidDataException
                                              or NotSupportedException
                                              or EndOfStreamException)
        {
            return RejectCapturedBlock(reason: $"block encoder translation {hash}: {exception.Message}");
        }
    }

    private static (nint Root, nint Pipeline) GetBlockEncoderPipeline(
        string hash)
    {
        if (!BlockEncoderPipelines.TryGetValue(
                key: hash,
                value: out var pipeline))
        {
            pipeline = BlockEncoderPipelines.GetOrAdd(
                key: hash,
                valueFactory: static identity => new Lazy<(nint Root, nint Pipeline)>(
                    valueFactory: () =>
                    {
                        var source = identity == CapturedBlockEncoderCompiler.ContainerHash
                            ? CapturedBlockEncoderCompiler.HostSource
                            : BlockEncoderTranslations[key: identity].Value.Source;

                        var result = CreateImageComputePipeline(
                            shaderSource: source,
                            outputFormat: GetBlockEncoderOutputFormat(hash: identity));

                        Console.Error.WriteLine(value: $"[graphics] IRX-BLOCK: host PSO created; shader={identity}.");

                        return result;
                    }));
        }

        return pipeline.Value;
    }

    private static uint GetBlockEncoderOutputFormat(
        string hash)
    {
        return NativeBlockProgramCompiler.IsNarrow(hash: hash)
            ? NarrowBlockOutputFormat
            : WideBlockOutputFormat;
    }

    // Admission is a view/geometry contract, not a decision about the writer ledger.
    // A one-subresource UAV is legal and uses the existing diagnostic ownership path.
    private static bool TryGetCapturedBlockGeometry(
        in ResourceDescription source,
        uint inputMip,
        in ResourceDescription destination,
        uint outputMip,
        uint groupsX,
        uint groupsY,
        out uint width,
        out uint height,
        out uint outputWidth,
        out uint outputHeight,
        out string reason,
        uint inputFormat = HostTextureViewFormats.Rgba8Srgb,
        uint outputFormat = WideBlockOutputFormat)
    {
        width = height = outputWidth = outputHeight = 0;
        reason = "resource format, access or layout";

        if (source.DepthOrArraySize != 1
            || destination.DepthOrArraySize != 1
            || inputFormat is not (HostTextureViewFormats.Rgba8Unorm or HostTextureViewFormats.Rgba8Srgb)
            || outputFormat is not (WideBlockOutputFormat or NarrowBlockOutputFormat)
            || destination.Format != outputFormat
            || source.Layout != 0
            || destination.Layout != 0x102
            || (source.Flags & 8U) != 0
            || (destination.Flags & 6U) != 4U
            || !HostTextureViewFormats.IsCompatible(
                guest: source,
                viewFormat: inputFormat))
        {
            return false;
        }

        reason = "invalid selected mip or texture geometry";

        if (!Texture2DGeometry.TryGetExtent(
                description: source,
                subresource: inputMip,
                width: out width,
                height: out height)
            || !Texture2DGeometry.TryGetExtent(
                description: destination,
                subresource: outputMip,
                width: out outputWidth,
                height: out outputHeight))
        {
            return false;
        }

        reason = "dispatch coverage";

        if (!CapturedBlockEncoderCompiler.ValidateDispatchCoverage(
                width: width,
                height: height,
                outputWidth: outputWidth,
                outputHeight: outputHeight,
                groupsX: groupsX,
                groupsY: groupsY))
        {
            return false;
        }

        reason = string.Empty;

        return true;
    }

    private static bool TryReadCapturedBlockInputView(
        byte[]? descriptor,
        out uint format,
        out uint mip)
    {
        format = 0;
        mip = 0;

        if (descriptor is not { Length: BlockEncoderViewBytes })
        {
            return false;
        }

        format = ReadDescriptorUInt32(
            bytes: descriptor,
            offset: 0);

        mip = ReadDescriptorUInt32(
            bytes: descriptor,
            offset: 16);

        return format is HostTextureViewFormats.Rgba8Unorm or HostTextureViewFormats.Rgba8Srgb
            && ReadDescriptorUInt32(
                bytes: descriptor,
                offset: 4)
            == (uint)D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D
            && ReadDescriptorUInt32(
                bytes: descriptor,
                offset: 8)
            == BlockEncoderDefaultMapping
            && ReadDescriptorUInt32(
                bytes: descriptor,
                offset: 20)
            == 1
            && ReadDescriptorUInt32(
                bytes: descriptor,
                offset: 24)
            == 0
            && ReadDescriptorUInt32(
                bytes: descriptor,
                offset: 28)
            == 0;
    }

    private static bool TryRecordCapturedBlockEncoder(
        nint self,
        RecordedCommandState state,
        ComputePipelineState metadata,
        uint x,
        uint y,
        uint z,
        uint flags)
    {
        var encodeBc7 = metadata.Hash == Bc7BlockEncoderCompiler.ContainerHash;

        var nativeHash = NativeBlockProgramCompiler.IsSupportedContainer(hash: metadata.Hash)
            ? metadata.Hash
            : null;

        var outputFormat = GetBlockEncoderOutputFormat(hash: metadata.Hash);

        if (!encodeBc7 && !EnableCapturedBlockEncoder)
        {
            return RejectCapturedBlock(
                reason:
                "exact lowering available; IRX_EXPERIMENTAL_BLOCK_ENCODER=1 required until differential GPU validation");
        }

        if (_host == null
            || Host(value: self) == 0
            || !CanExecuteDirectCompute(list: self)
            || flags != 0
            || z != 1
            || x is 0 or > 512
            || y != x
            || state.Compute.Signature != metadata.Root
            || !IsRootSignature(value: metadata.Root)
            || state.Compute.Tables.Count != 1
            || !state.Compute.Tables.TryGetValue(
                key: 0,
                value: out var table)
            || table == 0
            || table
            > (ulong)nint.MaxValue
            - (nativeHash == null
                ? 96UL
                : 112UL)
            || state.Compute.Constants.Count != 0
            || state.Compute.Views.Count != 0
            || state.MemoryBoundaries.Count >= MaximumMemoryOperations)
        {
            return RejectCapturedBlock(reason: "dispatch or root-table contract");
        }

        if (Convert.ToHexString(inArray: SHA256.HashData(source: RootSignatureBlob(value: metadata.Root)))
            != CapturedBlockEncoderCompiler.RootHash
            || !TryGetBlockEncoderLayout(
                hash: metadata.Hash,
                shaderBytes: metadata.Shader.Bytes,
                layout: out var layout))
        {
            return RejectCapturedBlock(reason: "container, root or native metadata identity");
        }

        if (!TryGetTextureSource(
                state: state,
                handle: table + layout.InputOffset,
                source: out var input)
            || input is not { Kind: BlockEncoderSrvKind })
        {
            return RejectCapturedBlock(reason: $"t71 source unavailable; shader={metadata.Hash}");
        }

        if (!TryReadCapturedBlockInputView(
                descriptor: input.Description,
                format: out var inputFormat,
                mip: out var inputMip))
        {
            return RejectCapturedBlock(
                reason: $"t71 view refused; shader={metadata.Hash}; format={inputFormat}; mip={inputMip}");
        }

        if (!SupportsHostTextureAccess(
                format: inputFormat,
                requiredSupport: D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_GATHER))
        {
            return RejectCapturedBlock(reason: $"host t71 gather unsupported; format={inputFormat}; mip={inputMip}");
        }

        if (!TryReadMappingRecord(
                address: table + layout.OutputOffset,
                result: out DescriptorToken token)
            || token.Tag != DescriptorTag
            || token.Kind != BlockEncoderUavKind)
        {
            return RejectCapturedBlock(
                reason: $"block UAV token unavailable; shader={metadata.Hash}; offset={layout.OutputOffset}");
        }

        if (!TryReadConstantDescriptor(
                address: table + layout.ConstantsOffset,
                minimum: CapturedBlockEncoderCompiler.ConstantBytes,
                descriptor: out var constants)
            || constants.Size != CapturedBlockEncoderCompiler.ConstantBytes)
        {
            return RejectCapturedBlock(
                reason: $"b5 constant buffer refused; shader={metadata.Hash}; offset={layout.ConstantsOffset}");
        }

        DescriptorMetadata? record;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(
                key: token.Id,
                value: out record);
        }

        if (record is not { Kind: BlockEncoderUavKind, Description: { Length: BlockEncoderViewBytes } uav }
            || record.Counter != 0
            || !IsResource(value: record.Resource)
            || input.Resource == record.Resource
            || ReadDescriptorUInt32(
                bytes: uav,
                offset: 0)
            != outputFormat
            || ReadDescriptorUInt32(
                bytes: uav,
                offset: 4)
            != (uint)D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D
            || ReadDescriptorUInt32(
                bytes: uav,
                offset: 12)
            != 0)
        {
            return RejectCapturedBlock(reason: $"typed block texture UAV required; format={outputFormat}");
        }

        var source = (ResourceObject*)input.Resource;
        var destination = (ResourceObject*)record.Resource;
        var from = source->Description;
        var to = destination->Description;

        var outputMip = ReadDescriptorUInt32(
            bytes: uav,
            offset: 8);

        if (source->Generation != input.Generation || destination->Generation != record.ResourceGeneration)
        {
            return RejectCapturedBlock(reason: "stale resource generation");
        }

        if (!TryGetCapturedBlockGeometry(
                source: from,
                inputMip: inputMip,
                destination: to,
                outputMip: outputMip,
                groupsX: x,
                groupsY: y,
                width: out var width,
                height: out var height,
                outputWidth: out var outputWidth,
                outputHeight: out var outputHeight,
                reason: out var reason,
                inputFormat: inputFormat,
                outputFormat: outputFormat))
        {
            return RejectCapturedBlock(
                reason: $"{reason}: inputMip={inputMip}; outputMip={outputMip}; "
                + $"input={from.Width}x{from.Height}/{from.MipLevels}; output={to.Width}x{to.Height}/{to.MipLevels}; "
                + $"flags=0x{from.Flags:X}/0x{to.Flags:X}; layouts=0x{from.Layout:X}/0x{to.Layout:X}; groups={x}x{y}x{z}");
        }

        if (source->Address == 0 || destination->Address == 0)
        {
            return RejectCapturedBlock(
                reason: $"missing backing address: input=0x{source->Address:X}; output=0x{destination->Address:X}");
        }

        if (!ResourceFootprint(
                description: from,
                info: out var fromFootprint)
            || !ResourceFootprint(
                description: to,
                info: out var toFootprint)
            || fromFootprint.Size == 0
            || toFootprint.Size == 0
            || fromFootprint.Size > ulong.MaxValue - source->Address
            || toFootprint.Size > ulong.MaxValue - destination->Address)
        {
            return RejectCapturedBlock(
                reason: $"invalid resource backing extent: inputMip={inputMip}; outputMip={outputMip}");
        }

        if (source->Address < destination->Address + toFootprint.Size
            && destination->Address < source->Address + fromFootprint.Size)
        {
            return RejectCapturedBlock(
                reason: $"virtual backing overlap: input=0x{source->Address:X}+{fromFootprint.Size}; "
                + $"output=0x{destination->Address:X}+{toFootprint.Size}");
        }

        if (!TryProveTextureTransferBacking(
                source: source,
                destination: destination,
                proof: out var proof,
                reason: out reason))
        {
            return RejectCapturedBlock(reason: $"physical backing: {reason}");
        }

        if (nativeHash == NativeBlockProgramCompiler.OpaqueBc1Container && width < 4)
        {
            return RejectCapturedBlock(reason: "opaque BC1 native bounds exclude sub-four-texel extents");
        }

        try
        {
            _ = GetBlockEncoderPipeline(hash: metadata.Hash);
        }
        catch (Exception exception) when (exception is NotSupportedException
                                              or InvalidOperationException
                                              or COMException)
        {
            return RejectCapturedBlock(reason: $"block encoder PSO {metadata.Hash}: {exception.Message}");
        }

        var output = new TextureSource(
            Handle: table + layout.OutputOffset,
            Token: token.Id,
            Kind: token.Kind,
            Resource: record.Resource,
            Generation: record.ResourceGeneration,
            Description: record.Description);

        state.RetainObject(value: input.Resource);
        state.RetainObject(value: output.Resource);

        var boundary = new CapturedBlockEncoderBoundary(
            Input: input,
            Output: output,
            ConstantHandle: table + layout.ConstantsOffset,
            InputMip: inputMip,
            OutputMip: outputMip,
            GroupsX: x,
            GroupsY: y,
            InputAddress: source->Address,
            OutputAddress: destination->Address,
            BackingProof: proof,
            EncodeBc7: encodeBc7,
            NativeEncoderHash: nativeHash,
            InputFormat: inputFormat,
            OutputFormat: outputFormat);

        SealMemoryBoundary(
            self: self,
            state: state,
            write: null,
            wait: null,
            copy: new DeferredCopy(
                Destination: 0,
                Source: 0,
                Size: 0,
                BlockEncoder: boundary));

        TraceGraphicsSuccess(
            message:
            $"[graphics] IRX-BLOCK: RECORDED {BlockEncoderName(encodeBc7: encodeBc7, nativeHash: nativeHash)} {width}x{height} -> {outputWidth}x{outputHeight}; "
            + $"inputMip={inputMip}; outputMip={outputMip}; inputFormat={inputFormat}; groups={x}x{y}; backing={reason}.");

        return true;
    }

    private static void ExecuteCapturedBlockEncoder(
        nint queue,
        CapturedBlockEncoderBoundary boundary)
    {
        if (queue == 0
            || !IsTextureSourceCurrent(source: boundary.Input)
            || !IsTextureSourceCurrent(source: boundary.Output))
        {
            throw new InvalidOperationException(message: "stale block encoder descriptor or generation");
        }

        var source = (ResourceObject*)boundary.Input.Resource;
        var destination = (ResourceObject*)boundary.Output.Resource;

        if (source->Address != boundary.InputAddress
            || destination->Address != boundary.OutputAddress
            || (boundary.BackingProof is { } proof
                && !IsTextureTransferBackingCurrent(
                    source: source,
                    destination: destination,
                    proof: proof)))
        {
            throw new InvalidOperationException(message: "block encoder backing changed before submission");
        }

        var from = source->Description;
        var to = destination->Description;

        if (!TryGetCapturedBlockGeometry(
                source: from,
                inputMip: boundary.InputMip,
                destination: to,
                outputMip: boundary.OutputMip,
                groupsX: boundary.GroupsX,
                groupsY: boundary.GroupsY,
                width: out var width,
                height: out var height,
                outputWidth: out var outputWidth,
                outputHeight: out var outputHeight,
                reason: out var reason,
                inputFormat: boundary.InputFormat,
                outputFormat: boundary.OutputFormat))
        {
            throw new InvalidOperationException(message: $"block encoder geometry changed before submission: {reason}");
        }

        Span<byte> bytes = stackalloc byte[256];
        bytes.Clear();

        var guest = bytes[..CapturedBlockEncoderCompiler.ConstantBytes];

        if (!TryReadConstantDescriptor(
                address: boundary.ConstantHandle,
                minimum: guest.Length,
                descriptor: out var cbv)
            || cbv.Size != guest.Length
            || !TryReadGuestMemory(
                address: cbv.Address,
                destination: guest)
            || !TryReadConstantDescriptor(
                address: boundary.ConstantHandle,
                minimum: guest.Length,
                descriptor: out var current)
            || !MatchesConstantDescriptor(
                leftDescriptor: cbv,
                rightDescriptor: current)
            || !CapturedBlockEncoderCompiler.ValidateParameters(
                data: guest,
                width: checked(width),
                height: height))
        {
            throw new InvalidOperationException(
                message: $"block encoder CBV refused; extent={width}x{height}; "
                + $"groups={boundary.GroupsX}x{boundary.GroupsY}; bytes={Convert.ToHexString(bytes: guest)}");
        }

        if (!CheckDecorationDestination(
                resource: boundary.Output.Resource,
                subresource: boundary.OutputMip,
                queue: queue,
                diagnostic: out var _))
        {
            throw new InvalidOperationException(message: "block encoder destination writer coherence refused");
        }

        if (!TryReadDecorationProducer(
                resource: boundary.Input.Resource,
                subresource: boundary.InputMip,
                queue: queue,
                diagnostic: out var diagnosticInput)
            || source->HostResource == 0)
        {
            if (TryOmitUnavailableProducer(
                    family: "BlockEncoderSource",
                    reason: "source mip has no admitted producer"))
            {
                return;
            }

            throw new InvalidOperationException(message: "block encoder source writer coherence refused");
        }

        CheckHostResult(
            resultCode: MaterializeHostResource(
                value: boundary.Output.Resource,
                host: out var host),
            operation: "block encoder UINT backing");

        RequireHostObject(
            value: host,
            name: "block encoder UINT backing");

        if (host == source->HostResource)
        {
            throw new InvalidOperationException(message: "block encoder host alias requires separate resources");
        }

        using var utility = AcquireUtilityContext(
            uploadBytes: 256,
            descriptorCount: 2);

        MapPlanarColorUpload(
            host: utility.Upload,
            snapshot: bytes);

        RecordCapturedBlockDispatch(
            list: utility.List,
            heapValue: utility.Heap,
            upload: utility.Upload,
            input: source->HostResource,
            output: host,
            inputMip: boundary.InputMip,
            outputMip: boundary.OutputMip,
            groupsX: boundary.GroupsX,
            groupsY: boundary.GroupsY,
            encodeBc7: boundary.EncodeBc7,
            nativeHash: boundary.NativeEncoderHash,
            inputFormat: boundary.InputFormat,
            outputFormat: boundary.OutputFormat);

        utility.SubmitAndWait(queue: queue);

        CheckHostResult(
            resultCode: _host->GetDeviceRemovedReason(),
            operation: "IRX block encoder device status");

        var diagnostic = boundary.NativeEncoderHash != null || !boundary.EncodeBc7 || diagnosticInput;

        if (diagnostic)
        {
            MarkDecorationDiagnosticWrite(
                queue: queue,
                resource: boundary.Output.Resource,
                subresource: boundary.OutputMip);
        }
        else
        {
            PublishCompleteColorMip(
                queue: queue,
                resource: boundary.Output.Resource,
                mip: boundary.OutputMip);
        }

        Interlocked.Increment(location: ref _dispatches);

        var count = Interlocked.Increment(location: ref _capturedBlocksCompleted);

        if (count <= 8 || (count & (count - 1)) == 0)
        {
            Console.Error.WriteLine(
                value: $"[graphics] IRX-BLOCK: GPU COMPLETED count={count}; "
                + $"{width}x{height} -> {outputWidth}x{outputHeight}; inputMip={boundary.InputMip}; "
                + $"outputMip={boundary.OutputMip}; inputFormat={boundary.InputFormat}; "
                + $"codec={BlockEncoderName(encodeBc7: boundary.EncodeBc7, nativeHash: boundary.NativeEncoderHash)}; diagnostic={diagnostic}.");
        }
    }

    private static string BlockEncoderName(
        bool encodeBc7,
        string? nativeHash)
    {
        return nativeHash switch
        {
            NativeBlockProgramCompiler.AlphaBc1Container => "BC1-alpha-native",
            NativeBlockProgramCompiler.OpaqueBc1Container => "BC1-opaque-native",
            NativeBlockProgramCompiler.TwoChannelContainer => "two-channel-native",
            var _ => encodeBc7
                ? "BC7"
                : "BC3"
        };
    }

    private static void RecordCapturedBlockDispatch(
        nint list,
        nint heapValue,
        nint upload,
        nint input,
        nint output,
        uint inputMip,
        uint outputMip,
        uint groupsX,
        uint groupsY,
        bool encodeBc7 = false,
        string? nativeHash = null,
        uint inputFormat = HostTextureViewFormats.Rgba8Srgb,
        uint outputFormat = WideBlockOutputFormat)
    {
        var hash = nativeHash
            ?? (encodeBc7
                ? Bc7BlockEncoderCompiler.ContainerHash
                : CapturedBlockEncoderCompiler.ContainerHash);

        var pipeline = GetBlockEncoderPipeline(hash: hash);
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

        _host->CreateShaderResourceView(
            pResource: (ID3D12Resource*)input,
            pDesc: &srv,
            DestDescriptor: cpu);

        cpu.ptr += _host->GetDescriptorHandleIncrementSize(DescriptorHeapType: 0);

        var uav = new D3D12_UNORDERED_ACCESS_VIEW_DESC
        {
            Format = (DXGI_FORMAT)outputFormat,
            ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D
        };

        uav.Anonymous.Texture2D.MipSlice = outputMip;

        _host->CreateUnorderedAccessView(
            pResource: (ID3D12Resource*)output,
            pCounterResource: null,
            pDesc: &uav,
            DestDescriptor: cpu);

        const uint shaderRead = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
        const uint unordered = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS;

        TransitionHostResource(
            list: list,
            resource: input,
            before: 0,
            after: shaderRead,
            subresource: inputMip);

        TransitionHostResource(
            list: list,
            resource: output,
            before: 0,
            after: unordered,
            subresource: outputMip);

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
            ThreadGroupCountX: groupsX,
            ThreadGroupCountY: groupsY,
            ThreadGroupCountZ: 1);

        TransitionHostResource(
            list: list,
            resource: output,
            before: unordered,
            after: 0,
            subresource: outputMip);

        TransitionHostResource(
            list: list,
            resource: input,
            before: shaderRead,
            after: 0,
            subresource: inputMip);
    }

    private static (nint Root, nint Pipeline) CreateImageComputePipeline(
        string shaderSource,
        uint outputFormat)
    {
        var feature = new D3D12_FEATURE_DATA_FORMAT_SUPPORT { Format = (DXGI_FORMAT)outputFormat };

        if ((int)_host->CheckFeatureSupport(
                Feature: D3D12_FEATURE.D3D12_FEATURE_FORMAT_SUPPORT,
                pFeatureSupportData: &feature,
                FeatureSupportDataSize: (uint)sizeof(D3D12_FEATURE_DATA_FORMAT_SUPPORT))
            < 0
            || (feature.Support2 & D3D12_FORMAT_SUPPORT2.D3D12_FORMAT_SUPPORT2_UAV_TYPED_STORE) == 0)
        {
            throw new NotSupportedException(
                message: $"image compute pipeline requires typed stores for format={outputFormat}");
        }

        var code = CompileHostShader(
                source: shaderSource,
                profile: "cs_5_1",
                report: Console.Error)
            ?? throw new InvalidOperationException(message: "block encoder shader compilation failed");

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
            CheckHostResult(
                resultCode: SerializeWorkbenchRoot(
                    description: &signature,
                    blob: &blob,
                    errors: &errors),
                operation: "block encoder root serialization");

            RequireHostObject(
                value: blob,
                name: "block encoder root blob");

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
                    operation: "block encoder root");

                RequireHostObject(
                    value: (nint)root,
                    name: "block encoder root");
            }

            fixed (byte* data = code)
            {
                var description = new D3D12_COMPUTE_PIPELINE_STATE_DESC
                {
                    pRootSignature = (ID3D12RootSignature*)root,
                    CS = new D3D12_SHADER_BYTECODE { pShaderBytecode = data, BytecodeLength = (nuint)code.Length }
                };

                // D3D12 accepted a cached image compute PSO that returned encoded RGB through an sRGB view.
                CheckHostResult(
                    resultCode: CreateWorkbenchComputePipeline(
                        description: &description,
                        iid: &pipelineId,
                        pipeline: &pipeline),
                    operation: "image compute PSO");

                RequireHostObject(
                    value: (nint)pipeline,
                    name: "block encoder PSO");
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
