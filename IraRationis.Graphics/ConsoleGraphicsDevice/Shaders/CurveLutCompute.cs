// /*
//  * @file CurveLutCompute.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\CurveLutCompute.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Compute;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int CurveUploadBytes = 512;

    private const int CurveDataOffset = 256;

    private static bool RejectCurveLut(
        string reason)
    {
        Console.Error.WriteLine(value: $"[graphics] curve-lut REFUSED: {reason}.");

        return false;
    }

    private static bool TryGetCurveOutput(
        ulong handle,
        out TextureSource? source,
        out uint format)
    {
        source = null;
        format = 0;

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

        format = desc.Format;

        if (resource->Generation != record.ResourceGeneration
            || desc.Dimension != 2
            || desc.Height != 1
            || desc.DepthOrArraySize != 1
            || desc.MipLevels != 1
            || desc.SampleCount != 1
            || desc.Width is 0 or > 16384
            || (desc.Flags & 4U) == 0
            || !CurveLutCompiler.SupportsFormat(format: format)
            || (record.Description is { } bytes
                && (bytes.Length != 40
                    || ReadDescriptorUInt32(
                        bytes: bytes,
                        offset: 0)
                    != format
                    || ReadDescriptorUInt32(
                        bytes: bytes,
                        offset: 4)
                    != 2
                    || ReadDescriptorUInt32(
                        bytes: bytes,
                        offset: 8)
                    != 0)))
        {
            Console.Error.WriteLine(
                value:
                $"[graphics] curve-lut UAV: dimension={desc.Dimension}; width={desc.Width}; format={format}; flags=0x{desc.Flags:X}.");

            return false;
        }

        var support = new D3D12_FEATURE_DATA_FORMAT_SUPPORT { Format = (DXGI_FORMAT)format };

        var result = (int)_host->CheckFeatureSupport(
            Feature: D3D12_FEATURE.D3D12_FEATURE_FORMAT_SUPPORT,
            pFeatureSupportData: &support,
            FeatureSupportDataSize: (uint)sizeof(D3D12_FEATURE_DATA_FORMAT_SUPPORT));

        if (result < 0 || (support.Support2 & D3D12_FORMAT_SUPPORT2.D3D12_FORMAT_SUPPORT2_UAV_TYPED_STORE) == 0)
        {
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

    private static bool TryGetCurveBuffer(
        TextureSource source,
        int curveBytes,
        out ulong address)
    {
        address = 0;

        if (curveBytes is not (CurveLutCompiler.CurveBytes or CurveLutCompiler.MaximumCurveBytes)
            || source.Description is not { Length: 40 } bytes
            || ReadDescriptorUInt32(
                bytes: bytes,
                offset: 0)
            != 0
            || ReadDescriptorUInt32(
                bytes: bytes,
                offset: 28)
            != CurveLutCompiler.SegmentBytes
            || ReadDescriptorUInt32(
                bytes: bytes,
                offset: 32)
            != 0
            || (ulong)ReadDescriptorUInt32(
                bytes: bytes,
                offset: 24)
            * CurveLutCompiler.SegmentBytes
            < (ulong)curveBytes
            || !TryGetTextureBuffer(
                source: source,
                address: out address))
        {
            return false;
        }

        var resource = (ResourceObject*)source.Resource;
        var offset = address - resource->Address;

        return offset <= resource->Description.Width
            && (ulong)curveBytes <= resource->Description.Width - offset
            && (ulong)curveBytes <= ulong.MaxValue - address;
    }

    private static bool TryRecordCurveLutCompute(
        nint self,
        RecordedCommandState state,
        ComputePipelineState metadata,
        uint x,
        uint y,
        uint z,
        uint flags)
    {
        var segments = CurveLutCompiler.SegmentCount(hash: metadata.Hash);
        var curveBytes = segments * CurveLutCompiler.SegmentBytes;

        if (segments == 0
            || _host == null
            || Host(value: self) == 0
            || !CanExecuteDirectCompute(list: self)
            || x is 0 or > 128
            || y != 1
            || z != 1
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
            || table > (ulong)nint.MaxValue - 80
            || state.Compute.Constants.Count != 0
            || state.Compute.Views.Count != 0
            || state.MemoryBoundaries.Count >= MaximumMemoryOperations
            || state.HostViews.Count > MaximumCommandHostViews - 2)
        {
            return RejectCurveLut(reason: "unsupported dispatch or root binding contract");
        }

        if (!TryGetTextureSource(
                state: state,
                handle: table,
                source: out var input)
            || input == null
            || !TryGetCurveBuffer(
                source: input,
                curveBytes: curveBytes,
                address: out var address)
            || !TryGetCurveOutput(
                handle: table + 32,
                source: out var output,
                format: out var format)
            || output == null
            || !TryReadConstantDescriptor(
                address: table + 64,
                minimum: CurveLutCompiler.ParameterBytes,
                descriptor: out var _))
        {
            WriteTextureTableEvidence(
                report: Console.Error,
                table: table);

            return RejectCurveLut(reason: "requires 32-byte structured SRV, typed Texture1D UAV and 16-byte CBV");
        }

        var resource = (ResourceObject*)output.Resource;

        if (!ResourceFootprint(
                description: resource->Description,
                info: out var extent)
            || resource->Address == 0
            || extent.Size > ulong.MaxValue - resource->Address
            || address > ulong.MaxValue - (ulong)curveBytes
            || (address < resource->Address + extent.Size && resource->Address < address + (ulong)curveBytes))
        {
            return RejectCurveLut(reason: "invalid or overlapping source/output extent");
        }

        state.RetainObject(value: input.Resource);
        state.RetainObject(value: output.Resource);

        if (MaterializeHostResource(
                value: output.Resource,
                host: out var outputHost)
            < 0
            || outputHost == 0
            || !TryCreateColorLutPipeline(
                metadata: metadata,
                state: state,
                root: out var root,
                pipeline: out var pipeline,
                curveFormat: format))
        {
            return RejectCurveLut(reason: "native UAV or compute PSO unavailable");
        }

        SealMemoryBoundary(
            self: self,
            state: state,
            write: null,
            wait: null,
            compute: new ColorLutComputeBoundary(
                Input: input,
                Output: output,
                Table: table,
                InputHost: 0,
                OutputHost: outputHost,
                Root: root,
                Pipeline: pipeline,
                CurveFormat: format,
                GroupsX: x,
                CurveBytes: curveBytes));

        TraceGraphicsSuccess(
            message:
            $"[graphics] curve-lut RECORDED: segments={segments}; groups={x}x1x1; width={resource->Description.Width}; format={format}.");

        return true;
    }

    private static void ExecuteCurveLutCompute(
        nint queue,
        ColorLutComputeBoundary boundary,
        OrderedTextureUploads? ordered)
    {
        if (!IsTextureSourceCurrent(source: boundary.Input)
            || !IsTextureSourceCurrent(source: boundary.Output)
            || !TryGetCurveBuffer(
                source: boundary.Input,
                curveBytes: boundary.CurveBytes,
                address: out var address)
            || GetResourceWriterQueue(resource: boundary.Input.Resource) != 0
            || !TryReadConstantDescriptor(
                address: boundary.Table + 64,
                minimum: CurveLutCompiler.ParameterBytes,
                descriptor: out var constants))
        {
            throw new InvalidOperationException(message: "Curve LUT source or descriptor changed before submission.");
        }

        var data = new byte[CurveUploadBytes];

        if (!TryReadGuestMemory(
                address: constants.Address,
                destination: data.AsSpan(
                    start: 0,
                    length: CurveLutCompiler.ParameterBytes))
            || !TryReadGuestMemory(
                address: address,
                destination: data.AsSpan(
                    start: CurveDataOffset,
                    length: boundary.CurveBytes))
            || !IsTextureSourceCurrent(source: boundary.Input)
            || !IsTextureSourceCurrent(source: boundary.Output)
            || !TryReadConstantDescriptor(
                address: boundary.Table + 64,
                minimum: CurveLutCompiler.ParameterBytes,
                descriptor: out var check)
            || !MatchesConstantDescriptor(
                leftDescriptor: constants,
                rightDescriptor: check))
        {
            throw new InvalidOperationException(
                message: "Curve LUT source snapshot unavailable or descriptor changed.");
        }

        var count = ReadDescriptorUInt32(
            bytes: data,
            offset: 4);

        var output = (ResourceObject*)boundary.Output.Resource;
        var writer = GetResourceWriterQueue(resource: boundary.Output.Resource);

        if ((writer != 0 && writer != queue)
            || count != output->Description.Width
            || count > boundary.GroupsX * CurveLutCompiler.ThreadsPerGroup)
        {
            throw new InvalidOperationException(
                message:
                $"Curve LUT output coverage/coherence unsupported: count={count}; width={output->Description.Width}; groups={boundary.GroupsX}.");
        }

        if (!float.IsFinite(
                f: BitConverter.UInt32BitsToSingle(
                    value: ReadDescriptorUInt32(
                        bytes: data,
                        offset: 0)))
            || !float.IsFinite(
                f: BitConverter.UInt32BitsToSingle(
                    value: ReadDescriptorUInt32(
                        bytes: data,
                        offset: 8)))
            || ReadDescriptorUInt32(
                bytes: data,
                offset: 8) is 0 or 0x80000000
            || !float.IsFinite(
                f: BitConverter.UInt32BitsToSingle(
                    value: ReadDescriptorUInt32(
                        bytes: data,
                        offset: 12))))
        {
            throw new InvalidOperationException(message: "Curve LUT parameters are non-finite or divisor is zero.");
        }

        for (var offset = CurveDataOffset; offset < CurveDataOffset + boundary.CurveBytes; offset += 4)
        {
            if (!float.IsFinite(
                    f: BitConverter.UInt32BitsToSingle(
                        value: ReadDescriptorUInt32(
                            bytes: data,
                            offset: offset))))
            {
                throw new InvalidOperationException(message: "Curve LUT coefficient is non-finite.");
            }
        }

        if (writer != queue)
        {
            ordered = null;
        }

        var completedMessage =
            $"[graphics] curve-lut GPU COMPLETED: segments={boundary.CurveBytes / CurveLutCompiler.SegmentBytes}; texels={count}; format={boundary.CurveFormat}; numerical equivalence unverified.";

        var utility = AcquireUtilityContext(
            uploadBytes: CurveUploadBytes,
            descriptorCount: 2,
            versioned: true);

        var transferred = false;

        try
        {
            utility.PrepareVersionedUpload(data: data);

            RecordCurveLutDispatch(
                utility: utility,
                outputHost: boundary.OutputHost,
                root: boundary.Root,
                pipeline: boundary.Pipeline,
                format: boundary.CurveFormat,
                groupsX: boundary.GroupsX);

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

    private static void RecordCurveLutDispatch(
        UtilityContext utility,
        nint outputHost,
        nint root,
        nint pipeline,
        uint format,
        uint groupsX)
    {
        var heap = (ID3D12DescriptorHeap*)utility.Heap;
        var cpu = heap->GetCPUDescriptorHandleForHeapStart();
        var gpu = heap->GetGPUDescriptorHandleForHeapStart();
        var increment = _host->GetDescriptorHandleIncrementSize(DescriptorHeapType: 0);
        var cbv = ((ID3D12Resource*)utility.Upload)->GetGPUVirtualAddress();

        if (cpu.ptr == 0 || gpu.ptr == 0 || increment == 0 || cbv == 0 || (cbv & 255UL) != 0)
        {
            throw new InvalidOperationException(message: "Curve LUT invalid native binding address.");
        }

        // Shared root contains an unused t0. Initialize its slot rather than retaining stale descriptors.
        var unused = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = (DXGI_FORMAT)28,
            ViewDimension = (D3D12_SRV_DIMENSION)4,
            Shader4ComponentMapping = 5768
        };

        unused.Anonymous.Texture2D.MipLevels = 1;

        _host->CreateShaderResourceView(
            pResource: null,
            pDesc: &unused,
            DestDescriptor: cpu);

        cpu.ptr += increment;

        var view = new D3D12_UNORDERED_ACCESS_VIEW_DESC
        {
            Format = (DXGI_FORMAT)format,
            ViewDimension = (D3D12_UAV_DIMENSION)2
        };

        _host->CreateUnorderedAccessView(
            pResource: (ID3D12Resource*)outputHost,
            pCounterResource: null,
            pDesc: &view,
            DestDescriptor: cpu);

        var commands = (ID3D12GraphicsCommandList*)utility.List;

        TransitionHostResource(
            list: utility.List,
            resource: outputHost,
            before: 0,
            after: 8);

        commands->SetDescriptorHeaps(
            NumDescriptorHeaps: 1,
            ppDescriptorHeaps: &heap);

        commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)pipeline);
        commands->SetComputeRootSignature(pRootSignature: (ID3D12RootSignature*)root);

        commands->SetComputeRootConstantBufferView(
            RootParameterIndex: 0,
            BufferLocation: cbv);

        commands->SetComputeRootConstantBufferView(
            RootParameterIndex: 1,
            BufferLocation: cbv + CurveDataOffset);

        commands->SetComputeRootDescriptorTable(
            RootParameterIndex: 2,
            BaseDescriptor: gpu);

        commands->Dispatch(
            ThreadGroupCountX: groupsX,
            ThreadGroupCountY: 1,
            ThreadGroupCountZ: 1);

        TransitionHostResource(
            list: utility.List,
            resource: outputHost,
            before: 8,
            after: 0);
    }
}
