// /*
//  * @file MaximumDepthDownsample.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\MaximumDepthDownsample.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Drawing;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.RootSignatures;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Raster;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int MaximumDepthVertexStride = 24;

    private static long _maximumDepthCompleted;

    private static long _maximumDepthBindings;

    private static readonly NativePipelineCache<GraphicsPipelineMetadata, MaximumDepthPipelineHandles>
        MaximumDepthPipelines = new(
            name: "maximum-depth",
            handles: static handles => (handles.Root, handles.Pipeline));

    private static bool IsMaximumDepthPair(
        GraphicsPipelineMetadata metadata)
    {
        return metadata.Shaders.Count == 2
            && metadata.Shaders.Any(
                predicate: s => s.Stage == 1 && s.Hash == DepthDownsampleCompiler.VertexContainerHash)
            && metadata.Shaders.Any(predicate: s => s.Stage == 2 && s.Hash == DepthDownsampleCompiler.ContainerHash);
    }

    private static void TraceMaximumDepthPipelineBinding(
        nint self,
        nint pipeline)
    {
        if (!IndexedUiSourceTraceEnabled || pipeline == 0)
        {
            return;
        }

        GraphicsPipelineMetadata? metadata;

        lock (PipelineGate)
        {
            _ = GraphicsPipelines.TryGetValue(
                key: pipeline,
                value: out metadata);
        }

        if (metadata is null || !IsMaximumDepthPair(metadata: metadata))
        {
            return;
        }

        var count = Interlocked.Increment(location: ref _maximumDepthBindings);

        if (count <= 8 || (count & (count - 1)) == 0)
        {
            Console.Error.WriteLine(
                value:
                $"[graphics] Maximum-depth producer BOUND: count={count}; list=0x{self:X}; pipeline=0x{pipeline:X}.");
        }
    }

    private static bool TryRecordMaximumDepthDownsample(
        nint self,
        RecordedCommandState state,
        uint vertices,
        uint instances,
        uint first,
        uint firstInstance)
    {
        GraphicsPipelineMetadata? metadata;

        lock (PipelineGate)
        {
            _ = GraphicsPipelines.TryGetValue(
                key: state.Pipeline,
                value: out metadata);
        }

        if (metadata is null || !IsMaximumDepthPair(metadata: metadata))
        {
            return false;
        }

        if (_host == null
            || Host(value: self) == 0
            || *(uint*)(self + 0x10) != 0
            || !metadata.IsStream
            || !metadata.CompleteStream
            || !HasMaximumDepthState(metadata: metadata)
            || metadata.Root == 0
            || metadata.Root != state.Graphics.Signature
            || !IsRootSignature(value: metadata.Root)
            || state.Topology != 4
            || vertices is not (3 or 6)
            || instances != 1
            || firstInstance != 0
            || state.Targets.Length != 0
            || state.Depth is not { } depth
            || state.Viewports is not [var viewport]
            || state.Scissors is not [var scissor]
            || state.Vertices.Count != 1
            || !state.Vertices.TryGetValue(
                key: 0,
                value: out var vertex)
            || vertex.FormatOrStride != MaximumDepthVertexStride
            || !TryGetRectangleVertexRange(
                vertex: vertex,
                first: first,
                count: vertices,
                range: out var range)
            || state.HostViews.Count > MaximumCommandHostViews - 4
            || state.MemoryBoundaries.Count >= MaximumMemoryOperations)
        {
            return RejectMaximumDepth(reason: "unverified pipeline state, root, IA or draw arguments");
        }

        // Native used-resource metadata alone is not proof of a guest descriptor's location.
        // The captured root contains a CBV range; do not reinterpret a CBV as a texture.
        // Accept only an actual, live SRV token at the selected binding. Refuse implicit/bindless
        // layouts until their descriptor address derivation is implemented.
        var rootBlob = RootSignatureBlob(value: metadata.Root);

        if (!RootDescriptorResolver.TryResolve(
                blob: rootBlob,
                kind: 0,
                register: 255,
                space: 1,
                visibility: 5,
                binding: out var binding)
            || !RootDescriptorResolver.HasPointClampSampler(
                blob: rootBlob,
                register: 0,
                space: 0,
                visibility: 5)
            || !state.Graphics.Tables.TryGetValue(
                key: binding.Parameter,
                value: out var table)
            || !RootDescriptorResolver.TryAddress(
                binding: binding,
                tableBase: table,
                stride: DescriptorStride(kind: 0),
                address: out var handle)
            || !TryGetTextureSource(
                state: state,
                handle: handle,
                source: out var source)
            || source is null
            || !TryGetEntityMaskSourcePlane(
                source: source,
                plane: out var plane)
            || (source.Description is { } view
                && (view.Length != 40
                    || ReadDescriptorUInt32(
                        bytes: view,
                        offset: 4)
                    != 4
                    || ReadDescriptorUInt32(
                        bytes: view,
                        offset: 16)
                    != 0
                    || ReadDescriptorUInt32(
                        bytes: view,
                        offset: 20) is not (1 or uint.MaxValue)
                    || ReadDescriptorUInt32(
                        bytes: view,
                        offset: 24)
                    != 0)))
        {
            return RejectMaximumDepth(
                reason: "explicit depth SRV unavailable; implicit resource binding not translated");
        }

        if (!TryResolveClear(
                self: self,
                handle: depth,
                kind: 21,
                host: out var targetHost,
                cpuHandle: out var dsv,
                viewFormat: out var format,
                guestResource: out var target,
                reportFailure: true)
            || format != (uint)EntityMaskHostDepthFormat
            || target == source.Resource)
        {
            return RejectMaximumDepth(reason: "depth target view");
        }

        var destination = (ResourceObject*)target;
        var from = (ResourceObject*)source.Resource;

        if (!IsFullEntityMaskDraw(
                attachment: destination->Description,
                viewport: viewport,
                scissor: scissor)
            || viewport.MinDepth != 0
            || viewport.MaxDepth != 1
            || !IsEntityMaskAttachment(description: from->Description)
            || from->Description.Width != destination->Description.Width * 2
            || from->Description.Height != destination->Description.Height * 2
            || !ResourceFootprint(
                description: from->Description,
                info: out var sourceFootprint)
            || !ResourceFootprint(
                description: destination->Description,
                info: out var targetFootprint)
            || !MaximumDepthDisjointVirtualRanges(
                a: from->Address,
                aBytes: sourceFootprint.Size,
                b: destination->Address,
                bBytes: targetFootprint.Size)
            || !TryProveTextureTransferBacking(
                source: from,
                destination: destination,
                proof: out var proof,
                reason: out var _))
        {
            return RejectMaximumDepth(reason: "unverified extent, coverage or physical backing separation");
        }

        state.RetainObject(value: source.Resource);

        if (MaterializeHostResource(
                value: source.Resource,
                host: out var sourceHost)
            < 0
            || sourceHost == 0
            || sourceHost == targetHost)
        {
            return RejectMaximumDepth(reason: "host depth source allocation or alias");
        }

        var native = MaximumDepthPipelines.Acquire(
            metadata: metadata,
            state: state);

        if (native is null)
        {
            _ = state.HostViews.EnsureCapacity(capacity: state.HostViews.Count + 2);

            if (!TryCreateMaximumDepthPipeline(
                    metadata: metadata,
                    root: out var createdRoot,
                    pipeline: out var createdPipeline))
            {
                return RejectMaximumDepth(reason: "host depth-only pipeline creation");
            }

            state.HostViews.Add(item: createdRoot);
            state.HostViews.Add(item: createdPipeline);

            native = new MaximumDepthPipelineHandles(
                Root: createdRoot,
                Pipeline: createdPipeline);

            MaximumDepthPipelines.Publish(
                metadata: metadata,
                value: native);
        }

        var root = native.Root;
        var pipeline = native.Pipeline;

        var draw = new MaximumDepthDraw(
            Source: new PlanarColorTextureBinding(
                Source: source,
                Host: sourceHost,
                DepthPlaneSubresource: plane),
            Target: target,
            Generation: destination->Generation,
            TargetHost: targetHost,
            Dsv: dsv,
            Root: root,
            Pipeline: pipeline,
            VertexAddress: range.Address,
            VertexCount: vertices,
            VertexBytes: range.Bytes,
            Viewport: viewport,
            Scissor: scissor,
            BackingProof: proof);

        SealMemoryBoundary(
            self: self,
            state: state,
            write: null,
            wait: null,
            copy: new DeferredCopy(
                Destination: 0,
                Source: 0,
                Size: 0,
                DepthDownsample: draw));

        TraceGraphicsSuccess(
            message:
            $"[graphics] Maximum-depth producer RECORDED: target=0x{destination->Address:X}; generation={destination->Generation}.");

        return true;
    }

    private static bool MaximumDepthDisjointVirtualRanges(
        ulong a,
        ulong aBytes,
        ulong b,
        ulong bBytes)
    {
        return a != 0
            && b != 0
            && aBytes != 0
            && bBytes != 0
            && aBytes <= ulong.MaxValue - a
            && bBytes <= ulong.MaxValue - b
            && (a + aBytes <= b || b + bBytes <= a);
    }

    private static bool TryGetMaximumDepthTable(
        ReadOnlySpan<byte> blob,
        out uint tableIndex)
    {
        tableIndex = 0;

        if (!RootDescriptorResolver.TryResolve(
                blob: blob,
                kind: 0,
                register: 255,
                space: 1,
                visibility: 5,
                binding: out var binding)
            || binding.DescriptorIndex != 0)
        {
            return false;
        }

        tableIndex = binding.Parameter;

        return true;
    }

    private static bool RejectMaximumDepth(
        string reason)
    {
        Console.Error.WriteLine(value: $"[graphics] Maximum-depth producer refused: {reason}.");

        return false;
    }

    private static bool HasMaximumDepthState(
        GraphicsPipelineMetadata metadata)
    {
        if (metadata.InputLayout is not [var position, var color, var uv]
            || !MatchesMaximumDepthElement(
                element: position,
                name: "POSITION",
                format: 6,
                offset: 0)
            || !MatchesMaximumDepthElement(
                element: color,
                name: "COLOR",
                format: 28,
                offset: 12)
            || !MatchesMaximumDepthElement(
                element: uv,
                name: "TEXCOORD",
                format: 16,
                offset: 16)
            || metadata.State.Count != 8)
        {
            return false;
        }

        // This is a full-depth initialization only with ALWAYS depth comparison, no
        // stencil test, no depth bounds, no culling and all samples enabled.
        var mask = metadata.State.FirstOrDefault(predicate: r => r.Kind == 9)
            ?.Bytes;

        var raster = metadata.State.FirstOrDefault(predicate: r => r.Kind == 10)
            ?.Bytes;

        var ds = metadata.State.FirstOrDefault(predicate: r => r.Kind == 21)
            ?.Bytes;

        return mask is { Length: 8 }
            && ReadDescriptorUInt32(
                bytes: mask,
                offset: 4)
            == uint.MaxValue
            && raster is { Length: 48 }
            && ReadDescriptorUInt32(
                bytes: raster,
                offset: 4)
            == 3
            && ReadDescriptorUInt32(
                bytes: raster,
                offset: 8)
            == 1
            && ReadDescriptorUInt32(
                bytes: raster,
                offset: 16)
            == 0
            && ReadDescriptorUInt32(
                bytes: raster,
                offset: 20)
            == 0
            && ReadDescriptorUInt32(
                bytes: raster,
                offset: 24)
            == 0
            && ReadDescriptorUInt32(
                bytes: raster,
                offset: 28)
            == 1
            && ReadDescriptorUInt32(
                bytes: raster,
                offset: 32)
            == 0
            && ReadDescriptorUInt32(
                bytes: raster,
                offset: 36)
            == 0
            && ReadDescriptorUInt32(
                bytes: raster,
                offset: 40)
            == 0
            && ReadDescriptorUInt32(
                bytes: raster,
                offset: 44)
            == 0
            && ds is { Length: 64 }
            && ReadDescriptorUInt32(
                bytes: ds,
                offset: 4)
            == 1
            && ReadDescriptorUInt32(
                bytes: ds,
                offset: 8)
            == 1
            && ReadDescriptorUInt32(
                bytes: ds,
                offset: 12)
            == 8
            && ReadDescriptorUInt32(
                bytes: ds,
                offset: 16)
            == 0
            && ReadDescriptorUInt32(
                bytes: ds,
                offset: 56)
            == 0;
    }

    private static bool MatchesMaximumDepthElement(
        VertexInputElement element,
        string name,
        uint format,
        uint offset)
    {
        return element.Name == name
            && element.Index == 0
            && element.Format == format
            && element.Slot == 0
            && element.Offset == offset
            && element.Class == 0
            && element.Step == 0;
    }

    private static bool TryCreateMaximumDepthPipeline(
        GraphicsPipelineMetadata metadata,
        out nint root,
        out nint pipeline)
    {
        root = 0;
        pipeline = 0;

        var vs = CompileHostShader(
            source: DepthDownsampleCompiler.VertexHostSource,
            profile: "vs_5_1",
            report: Console.Error);

        var ps = CompileHostShader(
            source: DepthDownsampleCompiler.HostSource,
            profile: "ps_5_1",
            report: Console.Error);

        if (vs is null || ps is null)
        {
            return false;
        }

        var range = new D3D12_DESCRIPTOR_RANGE1
            { RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, NumDescriptors = 1 };

        var parameter = new D3D12_ROOT_PARAMETER1
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL
        };

        parameter.Anonymous.DescriptorTable = new D3D12_ROOT_DESCRIPTOR_TABLE1
            { NumDescriptorRanges = 1, pDescriptorRanges = &range };

        var sampler = new D3D12_STATIC_SAMPLER_DESC
        {
            Filter = D3D12_FILTER.D3D12_FILTER_MIN_MAG_MIP_POINT,
            AddressU = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressV = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressW = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            MaxAnisotropy = 1,
            ComparisonFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_NEVER,
            MaxLOD = 0,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL
        };

        var signature = new D3D12_VERSIONED_ROOT_SIGNATURE_DESC
            { Version = D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1_1 };

        signature.Anonymous.Desc_1_1 = new D3D12_ROOT_SIGNATURE_DESC1
        {
            NumParameters = 1, pParameters = &parameter, NumStaticSamplers = 1, pStaticSamplers = &sampler,
            Flags = D3D12_ROOT_SIGNATURE_FLAGS.D3D12_ROOT_SIGNATURE_FLAG_ALLOW_INPUT_ASSEMBLER_INPUT_LAYOUT
        };

        nint blob = 0, errors = 0;
        void* nativeRoot = null;
        nint nativePipeline = 0;

        try
        {
            if (SerializeWorkbenchRoot(
                    description: &signature,
                    blob: &blob,
                    errors: &errors)
                < 0
                || blob == 0)
            {
                return false;
            }

            var bytes = ReadShaderBlob(
                blob: blob,
                limit: MaximumRootSignatureBytes);

            var iid = RootSignatureId;

            fixed (byte* data = bytes)
            {
                if (CreateWorkbenchRootSignature(
                        nodes: 0,
                        data: data,
                        size: (nuint)bytes.Length,
                        iid: &iid,
                        root: &nativeRoot)
                    < 0
                    || nativeRoot == null)
                {
                    return false;
                }
            }

            fixed (byte* position = "POSITION\0"u8)
            {
                fixed (byte* uv = "TEXCOORD\0"u8)
                {
                    var elements = stackalloc D3D12_INPUT_ELEMENT_DESC[2];

                    elements[0] = new D3D12_INPUT_ELEMENT_DESC
                        { SemanticName = (sbyte*)position, Format = (DXGI_FORMAT)6, AlignedByteOffset = 0 };

                    elements[1] = new D3D12_INPUT_ELEMENT_DESC
                        { SemanticName = (sbyte*)uv, Format = (DXGI_FORMAT)16, AlignedByteOffset = 16 };

                    nativePipeline = CreatePipelineCandidate(
                        root: nativeRoot,
                        vertexShader: vs,
                        pixelShader: ps,
                        pipeline: metadata,
                        report: Console.Error,
                        inputElements: elements,
                        inputCount: 2,
                        depthOnly: true);
                }
            }

            if (nativePipeline == 0)
            {
                return false;
            }

            root = (nint)nativeRoot;
            pipeline = nativePipeline;
            nativeRoot = null;
            nativePipeline = 0;

            return true;
        }
        finally
        {
            ReleaseHostObject(value: nativePipeline);
            ReleaseHostObject(value: (nint)nativeRoot);
            ReleaseHostObject(value: errors);
            ReleaseHostObject(value: blob);
        }
    }

    private static void ExecuteMaximumDepthDownsample(
        nint queue,
        MaximumDepthDraw draw)
    {
        if (!IsTextureSourceCurrent(source: draw.Source.Source)
            || !IsResource(value: draw.Target)
            || ((ResourceObject*)draw.Target)->Generation != draw.Generation
            || ((ResourceObject*)draw.Target)->HostResource != draw.TargetHost
            || ((ResourceObject*)draw.Source.Source.Resource)->HostResource != draw.Source.Host
            || (draw.BackingProof is { } proof
                && !IsTextureTransferBackingCurrent(
                    source: (ResourceObject*)draw.Source.Source.Resource,
                    destination: (ResourceObject*)draw.Target,
                    proof: proof)))
        {
            Environment.FailFast(message: "[graphics] Maximum-depth producer backing changed after recording.");
        }

        Span<byte> bytes = stackalloc byte[draw.VertexBytes];

        if (!TryReadGuestMemory(
                address: draw.VertexAddress,
                destination: bytes)
            || !CoversMaximumDepthViewport(bytes: bytes))
        {
            Environment.FailFast(
                message: "[graphics] Maximum-depth producer vertices do not prove full viewport coverage.");
        }

        if (!TryPreparePlanarColorTextures(
                queue: queue,
                textures: [draw.Source],
                lookupEnabled: false))
        {
            // No native draw has been submitted and no destination write is published.
            return;
        }

        ValidateDepthPlaneDestination(
            target: draw.Target,
            queue: queue);

        using var utility = AcquireUtilityContext(
            uploadBytes: (ulong)bytes.Length,
            descriptorCount: 1);

        MapPlanarColorUpload(
            host: utility.Upload,
            snapshot: bytes);

        var heap = (ID3D12DescriptorHeap*)utility.Heap;

        WriteHostTextureShaderView(
            source: draw.Source.Source,
            host: draw.Source.Host,
            handle: heap->GetCPUDescriptorHandleForHeapStart());

        var commands = (ID3D12GraphicsCommandList*)utility.List;
        var dsv = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = draw.Dsv };
        var viewport = draw.Viewport;
        var scissor = draw.Scissor;

        var vb = new D3D12_VERTEX_BUFFER_VIEW
        {
            BufferLocation = ((ID3D12Resource*)utility.Upload)->GetGPUVirtualAddress(),
            SizeInBytes = (uint)bytes.Length, StrideInBytes = MaximumDepthVertexStride
        };

        TransitionHostResource(
            list: utility.List,
            resource: draw.Source.Host,
            before: 0,
            after: EntityMaskShaderReadState,
            subresource: draw.Source.DepthPlaneSubresource ?? uint.MaxValue);

        TransitionHostResource(
            list: utility.List,
            resource: draw.TargetHost,
            before: 0,
            after: EntityMaskDepthWriteState);

        commands->SetDescriptorHeaps(
            NumDescriptorHeaps: 1,
            ppDescriptorHeaps: &heap);

        commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)draw.Pipeline);
        commands->SetGraphicsRootSignature(pRootSignature: (ID3D12RootSignature*)draw.Root);

        commands->SetGraphicsRootDescriptorTable(
            RootParameterIndex: 0,
            BaseDescriptor: heap->GetGPUDescriptorHandleForHeapStart());

        commands->IASetPrimitiveTopology(PrimitiveTopology: (D3D_PRIMITIVE_TOPOLOGY)4);

        commands->IASetVertexBuffers(
            StartSlot: 0,
            NumViews: 1,
            pViews: &vb);

        commands->RSSetViewports(
            NumViewports: 1,
            pViewports: &viewport);

        commands->RSSetScissorRects(
            NumRects: 1,
            pRects: &scissor);

        commands->OMSetRenderTargets(
            NumRenderTargetDescriptors: 0,
            pRenderTargetDescriptors: null,
            RTsSingleHandleToDescriptorRange: false,
            pDepthStencilDescriptor: &dsv);

        commands->DrawInstanced(
            VertexCountPerInstance: draw.VertexCount,
            InstanceCount: 1,
            StartVertexLocation: 0,
            StartInstanceLocation: 0);

        commands->OMSetRenderTargets(
            NumRenderTargetDescriptors: 0,
            pRenderTargetDescriptors: null,
            RTsSingleHandleToDescriptorRange: false,
            pDepthStencilDescriptor: null);

        TransitionHostResource(
            list: utility.List,
            resource: draw.TargetHost,
            before: EntityMaskDepthWriteState,
            after: 0);

        TransitionHostResource(
            list: utility.List,
            resource: draw.Source.Host,
            before: EntityMaskShaderReadState,
            after: 0,
            subresource: draw.Source.DepthPlaneSubresource ?? uint.MaxValue);

        utility.SubmitAndWait(queue: queue);

        PublishCompletedDepthPlane(
            target: draw.Target,
            queue: queue);

        Interlocked.Increment(location: ref _draws);
        var completed = Interlocked.Increment(location: ref _maximumDepthCompleted);

        if (completed <= 8 || (completed & (completed - 1)) == 0)
        {
            Console.Error.WriteLine(
                value:
                $"[graphics] Maximum-depth producer GPU COMPLETED: count={completed}; generation={draw.Generation}.");
        }
    }

    // Admit only a canonical oversize triangle or a two-triangle rectangle,
    // with the captured affine TEXCOORD relationship. No synthetic vertices.
    private static bool CoversMaximumDepthViewport(
        ReadOnlySpan<byte> bytes)
    {
        var count = bytes.Length / MaximumDepthVertexStride;

        if (bytes.Length % MaximumDepthVertexStride != 0 || count is not (3 or 6))
        {
            return false;
        }

        var first = 0;
        var second = 0;

        for (var i = 0; i < count; i++)
        {
            var v = bytes.Slice(
                start: i * MaximumDepthVertexStride,
                length: MaximumDepthVertexStride);

            var x = BinaryPrimitives.ReadSingleLittleEndian(source: v);
            var y = BinaryPrimitives.ReadSingleLittleEndian(source: v[4..]);
            var z = BinaryPrimitives.ReadSingleLittleEndian(source: v[8..]);
            var u = BinaryPrimitives.ReadSingleLittleEndian(source: v[16..]);
            var t = BinaryPrimitives.ReadSingleLittleEndian(source: v[20..]);

            if (!float.IsFinite(f: z) || z < 0 || z > 1 || u != (x + 1) * 0.5f || t != (1 - y) * 0.5f)
            {
                return false;
            }

            var bit = count == 3
                ? (x, y) switch { (-1f, 1f) => 1, (3f, 1f) => 2, (-1f, -3f) => 4, var _ => 0 }
                : (x, y) switch { (-1f, 1f) => 1, (1f, 1f) => 2, (-1f, -1f) => 4, (1f, -1f) => 8, var _ => 0 };

            if (bit == 0)
            {
                return false;
            }

            if (i < 3)
            {
                if ((first & bit) != 0)
                {
                    return false;
                }

                first |= bit;
            }
            else
            {
                if ((second & bit) != 0)
                {
                    return false;
                }

                second |= bit;
            }
        }

        return count == 3
            ? first == 7
            : (first | second) == 15 && (first & second) is 6 or 9;
    }

    private static void VerifyMaximumDepthCoverage()
    {
        Span<float> triangle = [-1, 1, 0, 0, 0, 0, 3, 1, 0, 0, 2, 0, -1, -3, 0, 0, 0, 2];
        var bytes = MemoryMarshal.AsBytes(span: triangle);

        if (!CoversMaximumDepthViewport(bytes: bytes))
        {
            throw new InvalidOperationException(message: "Maximum-depth full triangle rejected.");
        }

        triangle[index: 4] = 1;

        if (CoversMaximumDepthViewport(bytes: bytes))
        {
            throw new InvalidOperationException(message: "Maximum-depth invalid UV accepted.");
        }

        // Authored one-table root fixture. The captured CBV-only root must
        // be rejected; changing the range type to SRV exercises explicit binding.
        Span<byte> root = stackalloc byte[112];
        root.Clear();
        "DXBC"u8.CopyTo(destination: root);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: root[24..],
            value: 112);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: root[28..],
            value: 1);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: root[32..],
            value: 36);

        "RTS0"u8.CopyTo(destination: root[36..]);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: root[40..],
            value: 68);

        ReadOnlySpan<uint> words = [2, 1, 24, 0, 68, 1, 0, 5, 36, 1, 44, 0, 1, 255, 1, 0, 0];

        for (var index = 0; index < words.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: root[(44 + 4 * index)..],
                value: words[index: index]);
        }

        if (!TryGetMaximumDepthTable(
                blob: root,
                tableIndex: out var slot)
            || slot != 0
            || TryGetMaximumDepthTable(
                blob: root[..^1],
                tableIndex: out var _))
        {
            throw new InvalidOperationException(message: "Maximum-depth explicit SRV root contract failed.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: root[88..],
            value: 2);

        if (TryGetMaximumDepthTable(
                blob: root,
                tableIndex: out var _))
        {
            throw new InvalidOperationException(message: "Maximum-depth CBV was treated as SRV.");
        }

        Console.WriteLine(
            value: "[graphics-probe] Maximum-depth geometry and explicit root binding contracts passed (CPU only).");
    }
}
