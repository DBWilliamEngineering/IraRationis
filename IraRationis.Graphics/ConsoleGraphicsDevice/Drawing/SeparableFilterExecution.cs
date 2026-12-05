/*
 * @file SeparableFilterExecution.cs
 * @description Records and executes the translated texture filter against verified mip views.
 * @author Damon William
 * @date 2026-12-04
 * @details Waits for the source producer, preserves GPU authority, and propagates diagnostic content.
 */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Drawing;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.RootSignatures;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Raster;
using IraRationis.Shaders.Raster.SeparableFilter;
using IraRationis.Shaders.Raster.SeparableFilter.Models;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const uint FilterSrgb = (uint)DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
    private const uint FilterUnorm = (uint)DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;
    private const uint FilterReadState = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
    private const int FilterMaximumExtent = 16_384;
    private static readonly ConditionalWeakTable<GraphicsPipelineMetadata, StrongBox<SeparableFilterProgram?>>
        FilterPrograms = new();
    private static readonly NativePipelineCache<GraphicsPipelineMetadata, SeparableFilterPipeline> FilterPipelines =
        new("separable-filter", static value => (value.Root, value.State));

    private static SeparableFilterProgram? PrepareSeparableFilter(GraphicsPipelineMetadata metadata)
    {
        if (!metadata.IsStream || !metadata.CompleteStream || metadata.InputLayout is { Length: > 0 } ||
            metadata.Shaders.Count != 2 || !IsRootSignature(metadata.Root) ||
            metadata.Shaders.Find(static stage => stage.Stage == 1) is not { } vertex ||
            metadata.Shaders.Find(static stage => stage.Stage == 2) is not { } pixel ||
            vertex.Container.Bytes.Length > SeparableFilterCompiler.MaximumContainerBytes ||
            pixel.Container.Bytes.Length > SeparableFilterCompiler.MaximumContainerBytes)
        {
            return null;
        }

        const uint DesktopCbvRange = 2;
        const uint DesktopFilterCbvRegister = 27;
        const uint DesktopFilterSpace = 1;
        const uint PixelVisibility = 5;

        if (!RootDescriptorResolver.TryResolve(RootSignatureBlob(metadata.Root), DesktopCbvRange,
                DesktopFilterCbvRegister, DesktopFilterSpace, PixelVisibility, out var table) ||
            table is not { Parameter: 0, DescriptorIndex: 0 })
        {
            return null;
        }

        try
        {
            var vertexPrograms = NativeProgramReader.Read(ShaderContainer.Parse(vertex.Container.Bytes));
            var pixelPrograms = NativeProgramReader.Read(ShaderContainer.Parse(pixel.Container.Bytes));

            return vertexPrograms is [var vertexProgram] && SeparableFilterCompiler.MatchesVertex(vertexProgram) &&
                   pixelPrograms is [var pixelProgram]
                ? SeparableFilterCompiler.Translate(pixelProgram)
                : null;
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException or
                                              OverflowException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool TryRecordSeparableFilter(nint list, RecordedCommandState state, uint vertices,
        uint instances, uint first, uint firstInstance)
    {
        const uint TriangleList = (uint)D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST;

        if (vertices != 3 || instances != 1 || first != 0 || firstInstance != 0 || state.Topology != TriangleList ||
            state.Targets.Length != 1 || state.Depth.HasValue || state.Vertices.Count != 0 ||
            state.Graphics.Tables.Count != 1 || state.Graphics.Constants.Count != 0 || state.Graphics.Views.Count != 0)
        {
            return false;
        }

        GraphicsPipelineMetadata? metadata;

        lock (PipelineGate)
        {
            _ = GraphicsPipelines.TryGetValue(state.Pipeline, out metadata);
        }

        if (metadata is null || FilterPrograms.GetValue(metadata,
                    static value => new StrongBox<SeparableFilterProgram?>(PrepareSeparableFilter(value))).Value is not
                { } program)
        {
            return false;
        }

        if (_host == null || Host(list) == 0 || *(uint*)(list + 0x10) != 0 || metadata.Root != state.Graphics.Signature
            ||
            state.Viewports is not [var viewport] || state.Scissors is not [var scissor] ||
            !HasFullFilterCoverage(viewport, scissor) || state.HostViews.Count > MaximumCommandHostViews - 4 ||
            state.MemoryBoundaries.Count >= MaximumMemoryOperations
            || !TryReadSingleColorTargetFormat(metadata, out var format) ||
            format is not (FilterSrgb or FilterUnorm) || !HasLightingLookupState(metadata, format))
        {
            return RefuseSeparableFilter("pipeline state or full mip coverage differs");
        }

        if (!state.Graphics.Tables.TryGetValue(program.Image.Slot, out var table) ||
            !TryBufferInitializationHandle(table, program.Image, out var imageHandle) ||
            !TryBufferInitializationHandle(table, program.Taps, out var taps) ||
            !TryBufferInitializationHandle(table, program.Parameters, out var parameters) ||
            !TryGetTextureSource(state, imageHandle, out var source) || source == null ||
            !TryGetFilterSourceMip(source, out var sourceMip) ||
            MaterializeHostResource(source.Resource, out var sourceHost) < 0 || sourceHost == 0)
        {
            return RefuseSeparableFilter("native descriptor table or source mip unavailable");
        }

        Span<ColorPassAttachment> targets = stackalloc ColorPassAttachment[1];

        if (!TryResolveColorPassAttachments(list, state.Targets, [(DXGI_FORMAT)format], (uint)viewport.Width,
                (uint)viewport.Height, sourceHost, 0, targets, true))
        {
            return RefuseSeparableFilter("destination mip view unavailable or aliases source host resource");
        }

        var target = targets[0];
        var from = (ResourceObject*)source.Resource;
        var to = (ResourceObject*)target.Resource;

        if (!ResourceFootprint(from->Description, out var sourceFootprint) ||
            !ResourceFootprint(to->Description, out var targetFootprint) ||
            !MaximumDepthDisjointVirtualRanges(from->Address, sourceFootprint.Size, to->Address, targetFootprint.Size))
        {
            return RefuseSeparableFilter("source and target virtual extents are not disjoint");
        }

        if (!TryProveTextureTransferBacking(from, to, out var backing, out var reason, true))
        {
            return RefuseSeparableFilter(reason);
        }

        var pipeline = FilterPipelines.Acquire(metadata, state);

        if (pipeline is null)
        {
            pipeline = CreateSeparableFilterPipeline(metadata, program, format);

            if (pipeline is null)
            {
                return RefuseSeparableFilter("translated host pipeline creation failed");
            }

            state.HostViews.Add(pipeline.Root);
            state.HostViews.Add(pipeline.State);
            FilterPipelines.Publish(metadata, pipeline);
        }

        state.RetainObject(source.Resource);
        state.RetainObject(target.Resource);
        var retainedTaps = RetainFilterTapSource(state, taps);
        var draw = new SeparableFilterDraw(pipeline, new PlanarColorTextureBinding(source, sourceHost), sourceMip,
            target, taps, retainedTaps, parameters, backing, viewport, scissor);
        SealMemoryBoundary(list, state, null, null, new DeferredCopy(0, 0, 0, SeparableFilter: draw));
        TraceGraphicsSuccess($"[graphics] IRX-SEPARABLE-FILTER RECORDED: inputMip={sourceMip}; " +
                             $"outputSubresource={target.Subresource}; stepOffset={program.StepOffset}.");

        return true;
    }

    private static bool TryGetFilterSourceMip(TextureSource source, out uint mip)
    {
        mip = 0;
        var resource = (ResourceObject*)source.Resource;

        if (source.Description is not { Length: 40 } bytes ||
            resource->Description is not { Dimension: 3, DepthOrArraySize: 1, SampleCount: 1, SampleQuality: 0 })
        {
            return false;
        }

        var view = MemoryMarshal.Read<D3D12_SHADER_RESOURCE_VIEW_DESC>(bytes);
        mip = view.Anonymous.Texture2D.MostDetailedMip;

        return view is
               {
                   Format: DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM or DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM_SRGB,
                   ViewDimension: D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
                   Shader4ComponentMapping: DefaultFilterComponentMapping
               } &&
               view.Anonymous.Texture2D.MipLevels == 1 && view.Anonymous.Texture2D.PlaneSlice == 0 &&
               view.Anonymous.Texture2D.ResourceMinLODClamp == 0 && mip < resource->Description.MipLevels;
    }

    private static bool HasFullFilterCoverage(in D3D12_VIEWPORT viewport, in RECT scissor)
    {
        return viewport.TopLeftX == 0 && viewport.TopLeftY == 0 && viewport.MinDepth == 0 && viewport.MaxDepth == 1 &&
               viewport.Width is >= 1 and <= FilterMaximumExtent && viewport.Height is >= 1 and <= FilterMaximumExtent
               &&
               scissor.left == 0 && scissor.top == 0 && viewport.Width == scissor.right
               && viewport.Height == scissor.bottom;
    }

    private static bool RefuseSeparableFilter(string reason)
    {
        Console.Error.WriteLine($"[graphics] IRX-SEPARABLE-FILTER refused: {reason}.");

        return false;
    }

    private static SeparableFilterPipeline? CreateSeparableFilterPipeline(GraphicsPipelineMetadata metadata,
        SeparableFilterProgram program, uint format)
    {
        var vertex = CompileHostShader(LightingLookupCompiler.VertexSource, "vs_5_1", Console.Error);
        var pixel = CompileHostShader(program.PixelSource, "ps_5_1", Console.Error);

        if (vertex == null || pixel == null)
        {
            return null;
        }

        var texture = new D3D12_DESCRIPTOR_RANGE1
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV,
            NumDescriptors = 1
        };
        var parameters = stackalloc D3D12_ROOT_PARAMETER1[2];
        parameters[0] = new D3D12_ROOT_PARAMETER1
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL
        };
        parameters[0].Anonymous.DescriptorTable = new D3D12_ROOT_DESCRIPTOR_TABLE1
            { NumDescriptorRanges = 1, pDescriptorRanges = &texture };
        parameters[1] = new D3D12_ROOT_PARAMETER1
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL
        };
        var sampler = new D3D12_STATIC_SAMPLER_DESC
        {
            Filter = D3D12_FILTER.D3D12_FILTER_MIN_MAG_LINEAR_MIP_POINT,
            AddressU = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressV = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressW = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            MaxAnisotropy = 1,
            ComparisonFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_NEVER,
            MaxLOD = 12,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL
        };
        var signature = new D3D12_VERSIONED_ROOT_SIGNATURE_DESC
            { Version = D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1_1 };
        signature.Anonymous.Desc_1_1 = new D3D12_ROOT_SIGNATURE_DESC1
        {
            NumParameters = 2, pParameters = parameters, NumStaticSamplers = 1, pStaticSamplers = &sampler
        };
        nint blob = 0, errors = 0;
        void* root = null;

        try
        {
            if (SerializeWorkbenchRoot(&signature, &blob, &errors) < 0 || blob == 0)
            {
                return null;
            }

            var bytes = ReadShaderBlob(blob, MaximumRootSignatureBytes);
            var id = RootSignatureId;

            fixed (byte* data = bytes)
            {
                if (CreateWorkbenchRootSignature(0, data, (nuint)bytes.Length, &id, &root) < 0 || root == null)
                {
                    return null;
                }
            }

            var pipeline = CreatePipelineCandidate(root, vertex, pixel, metadata, Console.Error,
                allowDepthless: true, colorFormat: format);

            if (pipeline == 0)
            {
                return null;
            }

            var result = new SeparableFilterPipeline((nint)root, pipeline, program);
            root = null;

            return result;
        }
        finally
        {
            ReleaseHostObject((nint)root);
            ReleaseHostObject(errors);
            ReleaseHostObject(blob);
        }
    }

    private static void ExecuteSeparableFilter(nint queue, SeparableFilterDraw draw)
    {
        var target = draw.Target;
        var source = draw.Source.Source;

        if (!IsTextureSourceCurrent(source) || !IsResource(target.Resource) ||
            ((ResourceObject*)source.Resource)->HostResource != draw.Source.Host ||
            ((ResourceObject*)target.Resource)->Generation != target.ResourceGeneration ||
            ((ResourceObject*)target.Resource)->HostResource != target.Host ||
            (draw.Backing is { } proof && !IsTextureTransferBackingCurrent((ResourceObject*)source.Resource,
                (ResourceObject*)target.Resource, proof)))
        {
            throw new InvalidOperationException("Filter resource view or backing changed before submission.");
        }

        if (!CheckDecorationDestination(target.Resource, target.Subresource, queue, out _))
        {
            throw new InvalidOperationException("Filter destination is unavailable.");
        }

        if (!TryReadDecorationProducer(source.Resource, draw.SourceMip, queue, out var diagnostic))
        {
            if (TryOmitUnavailableProducer("SeparableFilterSource", "source mip is not ready on this queue"))
            {
                return;
            }

            throw new InvalidOperationException("Filter source mip is not ready on this queue.");
        }

        Span<byte> upload = stackalloc byte[SeparableFilterProgram.HostUploadBytes];
        upload.Clear();

        if (!TryGatherFilterUpload(draw, upload, out var count, out var failure))
        {
            var reason = $"Filter input contract refused: {failure}; stepOffset={draw.Pipeline.Program.StepOffset}; inputMip={draw.SourceMip}; outputSubresource={target.Subresource}.";

            if (TrySkipUnsubmittedGraphicsWork("SeparableFilter", reason))
            {
                return;
            }

            throw new InvalidOperationException(reason);
        }

        using var utility = AcquireUtilityContext(SeparableFilterProgram.HostUploadBytes, 1);
        MapPlanarColorUpload(utility.Upload, upload);
        var heap = (ID3D12DescriptorHeap*)utility.Heap;
        WriteHostTextureShaderView(source, draw.Source.Host, heap->GetCPUDescriptorHandleForHeapStart());
        var commands = (ID3D12GraphicsCommandList*)utility.List;
        var viewport = draw.Viewport;
        var scissor = draw.Scissor;
        TransitionHostResource(utility.List, draw.Source.Host, ColorPassCommonState, FilterReadState, draw.SourceMip);
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetGraphicsRootSignature((ID3D12RootSignature*)draw.Pipeline.Root);
        commands->SetPipelineState((ID3D12PipelineState*)draw.Pipeline.State);
        commands->SetGraphicsRootDescriptorTable(0, heap->GetGPUDescriptorHandleForHeapStart());
        commands->SetGraphicsRootConstantBufferView(1, ((ID3D12Resource*)utility.Upload)->GetGPUVirtualAddress());
        commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        commands->RSSetViewports(1, &viewport);
        commands->RSSetScissorRects(1, &scissor);
        BindColorPassAttachments(utility.List, [target], null);
        commands->DrawInstanced(3, 1, 0, 0);
        commands->OMSetRenderTargets(0, null, false, null);
        TransitionHostResource(utility.List, target.Host, ColorPassTargetState, ColorPassCommonState,
            target.Subresource);
        TransitionHostResource(utility.List, draw.Source.Host, FilterReadState, ColorPassCommonState, draw.SourceMip);
        utility.SubmitAndWait(queue);

        if (diagnostic)
        {
            MarkDecorationDiagnosticWrite(queue, target.Resource, target.Subresource);
        }
        else
        {
            PublishCompleteColorMip(queue, target.Resource, target.Subresource);
        }

        Interlocked.Increment(ref _draws);
        TraceGraphicsSuccess($"[graphics] IRX-SEPARABLE-FILTER COMPLETED: inputMip={draw.SourceMip}; " +
                             $"outputSubresource={target.Subresource}; taps={count}; diagnostic={diagnostic}.");
    }
}
