// SPDX-License-Identifier: GPL-3.0-or-later
// Reference-informed by ReVIctory's pipeline/state separation and VIctory-xmem's
// resource ownership rules. Shader identities and vertex behavior from local captures.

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
        MaximumDepthPipelines = new("maximum-depth", static handles => (handles.Root, handles.Pipeline));

    private static bool IsMaximumDepthPair(GraphicsPipelineMetadata metadata)
    {
        return metadata.Shaders.Count == 2 &&
               metadata.Shaders.Any(s => s.Stage == 1 && s.Hash == DepthDownsampleCompiler.VertexContainerHash) &&
               metadata.Shaders.Any(s => s.Stage == 2 && s.Hash == DepthDownsampleCompiler.ContainerHash);
    }

    private static void TraceMaximumDepthPipelineBinding(nint self, nint pipeline)
    {
        if (!IndexedUiSourceTraceEnabled || pipeline == 0)
        {
            return;
        }

        GraphicsPipelineMetadata? metadata;

        lock (PipelineGate)
        {
            _ = GraphicsPipelines.TryGetValue(pipeline, out metadata);
        }

        if (metadata is null || !IsMaximumDepthPair(metadata))
        {
            return;
        }

        var count = Interlocked.Increment(ref _maximumDepthBindings);

        if (count <= 8 || (count & (count - 1)) == 0)
        {
            Console.Error.WriteLine(
                $"[graphics] Maximum-depth producer BOUND: count={count}; list=0x{self:X}; pipeline=0x{pipeline:X}.");
        }
    }

    private static bool TryRecordMaximumDepthDownsample(nint self, RecordedCommandState state, uint vertices,
        uint instances, uint first, uint firstInstance)
    {
        GraphicsPipelineMetadata? metadata;

        lock (PipelineGate)
        {
            _ = GraphicsPipelines.TryGetValue(state.Pipeline, out metadata);
        }

        if (metadata is null || !IsMaximumDepthPair(metadata))
        {
            return false;
        }

        if (_host == null || Host(self) == 0 || *(uint*)(self + 0x10) != 0 ||
            !metadata.IsStream || !metadata.CompleteStream || !HasMaximumDepthState(metadata) ||
            metadata.Root == 0 || metadata.Root != state.Graphics.Signature ||
            !IsRootSignature(metadata.Root) ||
            state.Topology != 4 || vertices is not (3 or 6) || instances != 1 || firstInstance != 0 ||
            state.Targets.Length != 0 || state.Depth is not { } depth ||
            state.Viewports is not [var viewport] || state.Scissors is not [var scissor] ||
            state.Vertices.Count != 1 || !state.Vertices.TryGetValue(0, out var vertex) ||
            vertex.FormatOrStride != MaximumDepthVertexStride ||
            !TryGetRectangleVertexRange(vertex, first, vertices, out var range) ||
            state.HostViews.Count > MaximumCommandHostViews - 4 ||
            state.MemoryBoundaries.Count >= MaximumMemoryOperations)
        {
            return RejectMaximumDepth("unverified pipeline state, root, IA or draw arguments");
        }

        // Native used-resource metadata alone is not proof of a guest descriptor's location.
        // The captured root contains a CBV range; do not reinterpret a CBV as a texture.
        // Accept only an actual, live SRV token at the selected binding. Refuse implicit/bindless
        // layouts until their descriptor address derivation is implemented.
        var rootBlob = RootSignatureBlob(metadata.Root);

        if (!RootDescriptorResolver.TryResolve(rootBlob, 0, 255, 1, 5, out var binding) ||
            !RootDescriptorResolver.HasPointClampSampler(rootBlob, 0, 0, 5) ||
            !state.Graphics.Tables.TryGetValue(binding.Parameter, out var table) ||
            !RootDescriptorResolver.TryAddress(binding, table, DescriptorStride(0), out var handle) ||
            !TryGetTextureSource(state, handle, out var source) || source is null ||
            !TryGetEntityMaskSourcePlane(source, out var plane) ||
            (source.Description is { } view && (view.Length != 40 || ReadDescriptorUInt32(view, 4) != 4 ||
                                                ReadDescriptorUInt32(view, 16) != 0
                                                || ReadDescriptorUInt32(view, 20) is not (1 or uint.MaxValue) ||
                                                ReadDescriptorUInt32(view, 24) != 0)))
        {
            return RejectMaximumDepth("explicit depth SRV unavailable; implicit resource binding not translated");
        }

        if (!TryResolveClear(self, depth, 21, out var targetHost, out var dsv, out var format, out var target, true) ||
            format != (uint)EntityMaskHostDepthFormat || target == source.Resource)
        {
            return RejectMaximumDepth("depth target view");
        }

        var destination = (ResourceObject*)target;
        var from = (ResourceObject*)source.Resource;

        if (!IsFullEntityMaskDraw(destination->Description, viewport, scissor) ||
            viewport.MinDepth != 0 || viewport.MaxDepth != 1 ||
            !IsEntityMaskAttachment(from->Description) ||
            from->Description.Width != destination->Description.Width * 2 ||
            from->Description.Height != destination->Description.Height * 2 ||
            !ResourceFootprint(from->Description, out var sourceFootprint) ||
            !ResourceFootprint(destination->Description, out var targetFootprint) ||
            !MaximumDepthDisjointVirtualRanges(from->Address, sourceFootprint.Size, destination->Address,
                targetFootprint.Size) ||
            !TryProveTextureTransferBacking(from, destination, out var proof, out _))
        {
            return RejectMaximumDepth("unverified extent, coverage or physical backing separation");
        }

        state.RetainObject(source.Resource);

        if (MaterializeHostResource(source.Resource, out var sourceHost) < 0 || sourceHost == 0 ||
            sourceHost == targetHost)
        {
            return RejectMaximumDepth("host depth source allocation or alias");
        }

        var native = MaximumDepthPipelines.Acquire(metadata, state);

        if (native is null)
        {
            _ = state.HostViews.EnsureCapacity(state.HostViews.Count + 2);

            if (!TryCreateMaximumDepthPipeline(metadata, out var createdRoot, out var createdPipeline))
            {
                return RejectMaximumDepth("host depth-only pipeline creation");
            }

            state.HostViews.Add(createdRoot);
            state.HostViews.Add(createdPipeline);
            native = new MaximumDepthPipelineHandles(createdRoot, createdPipeline);
            MaximumDepthPipelines.Publish(metadata, native);
        }

        var root = native.Root;
        var pipeline = native.Pipeline;
        var draw = new MaximumDepthDraw(new PlanarColorTextureBinding(source, sourceHost, plane), target,
            destination->Generation, targetHost, dsv, root, pipeline, range.Address, vertices,
            range.Bytes, viewport, scissor, proof);
        SealMemoryBoundary(self, state, null, null, new DeferredCopy(0, 0, 0, DepthDownsample: draw));
        TraceGraphicsSuccess(
            $"[graphics] Maximum-depth producer RECORDED: target=0x{destination->Address:X}; generation={destination->Generation}.");

        return true;
    }

    private static bool MaximumDepthDisjointVirtualRanges(ulong a, ulong aBytes, ulong b, ulong bBytes)
    {
        return a != 0 && b != 0 && aBytes != 0 && bBytes != 0 && aBytes <= ulong.MaxValue - a &&
               bBytes <= ulong.MaxValue - b && (a + aBytes <= b || b + bBytes <= a);
    }

    private static bool TryGetMaximumDepthTable(ReadOnlySpan<byte> blob, out uint tableIndex)
    {
        tableIndex = 0;

        if (!RootDescriptorResolver.TryResolve(blob, 0, 255, 1, 5, out var binding) || binding.DescriptorIndex != 0)
        {
            return false;
        }

        tableIndex = binding.Parameter;

        return true;
    }

    private static bool RejectMaximumDepth(string reason)
    {
        Console.Error.WriteLine($"[graphics] Maximum-depth producer refused: {reason}.");

        return false;
    }

    private static bool HasMaximumDepthState(GraphicsPipelineMetadata metadata)
    {
        if (metadata.InputLayout is not [var position, var color, var uv] ||
            !MatchesMaximumDepthElement(position, "POSITION", 6, 0) ||
            !MatchesMaximumDepthElement(color, "COLOR", 28, 12) ||
            !MatchesMaximumDepthElement(uv, "TEXCOORD", 16, 16) || metadata.State.Count != 8)
        {
            return false;
        }

        // This is a full-depth initialization only with ALWAYS depth comparison, no
        // stencil test, no depth bounds, no culling and all samples enabled.
        var mask = metadata.State.FirstOrDefault(r => r.Kind == 9)?.Bytes;
        var raster = metadata.State.FirstOrDefault(r => r.Kind == 10)?.Bytes;
        var ds = metadata.State.FirstOrDefault(r => r.Kind == 21)?.Bytes;

        return mask is { Length: 8 } && ReadDescriptorUInt32(mask, 4) == uint.MaxValue &&
               raster is { Length: 48 } && ReadDescriptorUInt32(raster, 4) == 3 &&
               ReadDescriptorUInt32(raster, 8) == 1 && ReadDescriptorUInt32(raster, 16) == 0 &&
               ReadDescriptorUInt32(raster, 20) == 0 && ReadDescriptorUInt32(raster, 24) == 0 &&
               ReadDescriptorUInt32(raster, 28) == 1 && ReadDescriptorUInt32(raster, 32) == 0 &&
               ReadDescriptorUInt32(raster, 36) == 0 && ReadDescriptorUInt32(raster, 40) == 0 &&
               ReadDescriptorUInt32(raster, 44) == 0 &&
               ds is { Length: 64 } && ReadDescriptorUInt32(ds, 4) == 1 &&
               ReadDescriptorUInt32(ds, 8) == 1 && ReadDescriptorUInt32(ds, 12) == 8 &&
               ReadDescriptorUInt32(ds, 16) == 0 && ReadDescriptorUInt32(ds, 56) == 0;
    }

    private static bool MatchesMaximumDepthElement(VertexInputElement element, string name, uint format, uint offset)
    {
        return element.Name == name && element.Index == 0 && element.Format == format && element.Slot == 0 &&
               element.Offset == offset && element.Class == 0 && element.Step == 0;
    }

    private static bool TryCreateMaximumDepthPipeline(GraphicsPipelineMetadata metadata, out nint root,
        out nint pipeline)
    {
        root = 0;
        pipeline = 0;
        var vs = CompileHostShader(DepthDownsampleCompiler.VertexHostSource, "vs_5_1", Console.Error);
        var ps = CompileHostShader(DepthDownsampleCompiler.HostSource, "ps_5_1", Console.Error);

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
            if (SerializeWorkbenchRoot(&signature, &blob, &errors) < 0 || blob == 0)
            {
                return false;
            }

            var bytes = ReadShaderBlob(blob, MaximumRootSignatureBytes);
            var iid = RootSignatureId;

            fixed (byte* data = bytes)
            {
                if (CreateWorkbenchRootSignature(0, data, (nuint)bytes.Length, &iid, &nativeRoot) < 0
                    || nativeRoot == null)
                {
                    return false;
                }
            }

            fixed (byte* position = "POSITION\0"u8)
            fixed (byte* uv = "TEXCOORD\0"u8)
            {
                var elements = stackalloc D3D12_INPUT_ELEMENT_DESC[2];
                elements[0] = new D3D12_INPUT_ELEMENT_DESC
                    { SemanticName = (sbyte*)position, Format = (DXGI_FORMAT)6, AlignedByteOffset = 0 };
                elements[1] = new D3D12_INPUT_ELEMENT_DESC
                    { SemanticName = (sbyte*)uv, Format = (DXGI_FORMAT)16, AlignedByteOffset = 16 };
                nativePipeline = CreatePipelineCandidate(nativeRoot, vs, ps, metadata, Console.Error,
                    inputElements: elements, inputCount: 2, depthOnly: true);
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
            ReleaseHostObject(nativePipeline);
            ReleaseHostObject((nint)nativeRoot);
            ReleaseHostObject(errors);
            ReleaseHostObject(blob);
        }
    }

    private static void ExecuteMaximumDepthDownsample(nint queue, MaximumDepthDraw draw)
    {
        if (!IsTextureSourceCurrent(draw.Source.Source) || !IsResource(draw.Target) ||
            ((ResourceObject*)draw.Target)->Generation != draw.Generation ||
            ((ResourceObject*)draw.Target)->HostResource != draw.TargetHost ||
            ((ResourceObject*)draw.Source.Source.Resource)->HostResource != draw.Source.Host ||
            (draw.BackingProof is { } proof && !IsTextureTransferBackingCurrent(
                (ResourceObject*)draw.Source.Source.Resource, (ResourceObject*)draw.Target, proof)))
        {
            Environment.FailFast("[graphics] Maximum-depth producer backing changed after recording.");
        }

        Span<byte> bytes = stackalloc byte[draw.VertexBytes];

        if (!TryReadGuestMemory(draw.VertexAddress, bytes) || !CoversMaximumDepthViewport(bytes))
        {
            Environment.FailFast("[graphics] Maximum-depth producer vertices do not prove full viewport coverage.");
        }

        if (!TryPreparePlanarColorTextures(queue, [draw.Source], false))
        {
            // No native draw has been submitted and no destination write is published.
            return;
        }

        ValidateDepthPlaneDestination(draw.Target, queue);
        using var utility = AcquireUtilityContext((ulong)bytes.Length, 1);
        MapPlanarColorUpload(utility.Upload, bytes);
        var heap = (ID3D12DescriptorHeap*)utility.Heap;
        WriteHostTextureShaderView(draw.Source.Source, draw.Source.Host, heap->GetCPUDescriptorHandleForHeapStart());
        var commands = (ID3D12GraphicsCommandList*)utility.List;
        var dsv = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = draw.Dsv };
        var viewport = draw.Viewport;
        var scissor = draw.Scissor;
        var vb = new D3D12_VERTEX_BUFFER_VIEW
        {
            BufferLocation = ((ID3D12Resource*)utility.Upload)->GetGPUVirtualAddress(),
            SizeInBytes = (uint)bytes.Length, StrideInBytes = MaximumDepthVertexStride
        };
        TransitionHostResource(utility.List, draw.Source.Host, 0, EntityMaskShaderReadState,
            draw.Source.DepthPlaneSubresource ?? uint.MaxValue);
        TransitionHostResource(utility.List, draw.TargetHost, 0, EntityMaskDepthWriteState);
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetPipelineState((ID3D12PipelineState*)draw.Pipeline);
        commands->SetGraphicsRootSignature((ID3D12RootSignature*)draw.Root);
        commands->SetGraphicsRootDescriptorTable(0, heap->GetGPUDescriptorHandleForHeapStart());
        commands->IASetPrimitiveTopology((D3D_PRIMITIVE_TOPOLOGY)4);
        commands->IASetVertexBuffers(0, 1, &vb);
        commands->RSSetViewports(1, &viewport);
        commands->RSSetScissorRects(1, &scissor);
        commands->OMSetRenderTargets(0, null, false, &dsv);
        commands->DrawInstanced(draw.VertexCount, 1, 0, 0);
        commands->OMSetRenderTargets(0, null, false, null);
        TransitionHostResource(utility.List, draw.TargetHost, EntityMaskDepthWriteState, 0);
        TransitionHostResource(utility.List, draw.Source.Host, EntityMaskShaderReadState, 0,
            draw.Source.DepthPlaneSubresource ?? uint.MaxValue);
        utility.SubmitAndWait(queue);
        PublishCompletedDepthPlane(draw.Target, queue);
        Interlocked.Increment(ref _draws);
        var completed = Interlocked.Increment(ref _maximumDepthCompleted);

        if (completed <= 8 || (completed & (completed - 1)) == 0)
        {
            Console.Error.WriteLine(
                $"[graphics] Maximum-depth producer GPU COMPLETED: count={completed}; generation={draw.Generation}.");
        }
    }

    // Admit only a canonical oversize triangle or a two-triangle rectangle,
    // with the captured affine TEXCOORD relationship. No synthetic vertices.
    private static bool CoversMaximumDepthViewport(ReadOnlySpan<byte> bytes)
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
            var v = bytes.Slice(i * MaximumDepthVertexStride, MaximumDepthVertexStride);
            var x = BinaryPrimitives.ReadSingleLittleEndian(v);
            var y = BinaryPrimitives.ReadSingleLittleEndian(v[4..]);
            var z = BinaryPrimitives.ReadSingleLittleEndian(v[8..]);
            var u = BinaryPrimitives.ReadSingleLittleEndian(v[16..]);
            var t = BinaryPrimitives.ReadSingleLittleEndian(v[20..]);

            if (!float.IsFinite(z) || z < 0 || z > 1 || u != (x + 1) * 0.5f || t != (1 - y) * 0.5f)
            {
                return false;
            }

            var bit = count == 3
                ? (x, y) switch { (-1f, 1f) => 1, (3f, 1f) => 2, (-1f, -3f) => 4, _ => 0 }
                : (x, y) switch { (-1f, 1f) => 1, (1f, 1f) => 2, (-1f, -1f) => 4, (1f, -1f) => 8, _ => 0 };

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

        return count == 3 ? first == 7 : (first | second) == 15 && (first & second) is 6 or 9;
    }

    private static void VerifyMaximumDepthCoverage()
    {
        Span<float> triangle = [-1, 1, 0, 0, 0, 0, 3, 1, 0, 0, 2, 0, -1, -3, 0, 0, 0, 2];
        var bytes = MemoryMarshal.AsBytes(triangle);

        if (!CoversMaximumDepthViewport(bytes))
        {
            throw new InvalidOperationException("Maximum-depth full triangle rejected.");
        }

        triangle[4] = 1;

        if (CoversMaximumDepthViewport(bytes))
        {
            throw new InvalidOperationException("Maximum-depth invalid UV accepted.");
        }

        // Authored one-table root fixture. The captured CBV-only root must
        // be rejected; changing the range type to SRV exercises explicit binding.
        Span<byte> root = stackalloc byte[112];
        root.Clear();
        "DXBC"u8.CopyTo(root);
        BinaryPrimitives.WriteUInt32LittleEndian(root[24..], 112);
        BinaryPrimitives.WriteUInt32LittleEndian(root[28..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(root[32..], 36);
        "RTS0"u8.CopyTo(root[36..]);
        BinaryPrimitives.WriteUInt32LittleEndian(root[40..], 68);
        ReadOnlySpan<uint> words = [2, 1, 24, 0, 68, 1, 0, 5, 36, 1, 44, 0, 1, 255, 1, 0, 0];

        for (var index = 0; index < words.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(root[(44 + 4 * index)..], words[index]);
        }

        if (!TryGetMaximumDepthTable(root, out var slot) || slot != 0 ||
            TryGetMaximumDepthTable(root[..^1], out _))
        {
            throw new InvalidOperationException("Maximum-depth explicit SRV root contract failed.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(root[88..], 2);

        if (TryGetMaximumDepthTable(root, out _))
        {
            throw new InvalidOperationException("Maximum-depth CBV was treated as SRV.");
        }

        Console.WriteLine(
            "[graphics-probe] Maximum-depth geometry and explicit root binding contracts passed (CPU only).");
    }
}
