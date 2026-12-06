// /*
//  * @file SeparableFilterExecution.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\SeparableFilterExecution.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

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
        new(
            name: "separable-filter",
            handles: static value => (value.Root, value.State));

    private static SeparableFilterProgram? PrepareSeparableFilter(
        GraphicsPipelineMetadata metadata)
    {
        if (!metadata.IsStream
            || !metadata.CompleteStream
            || metadata.InputLayout is { Length: > 0 }
            || metadata.Shaders.Count != 2
            || !IsRootSignature(value: metadata.Root)
            || metadata.Shaders.Find(match: static stage => stage.Stage == 1) is not { } vertex
            || metadata.Shaders.Find(match: static stage => stage.Stage == 2) is not { } pixel
            || vertex.Container.Bytes.Length > SeparableFilterCompiler.MaximumContainerBytes
            || pixel.Container.Bytes.Length > SeparableFilterCompiler.MaximumContainerBytes)
        {
            return null;
        }

        const uint desktopCbvRange = 2;
        const uint desktopFilterCbvRegister = 27;
        const uint desktopFilterSpace = 1;
        const uint pixelVisibility = 5;

        if (!RootDescriptorResolver.TryResolve(
                blob: RootSignatureBlob(value: metadata.Root),
                kind: desktopCbvRange,
                register: desktopFilterCbvRegister,
                space: desktopFilterSpace,
                visibility: pixelVisibility,
                binding: out var table)
            || table is not { Parameter: 0, DescriptorIndex: 0 })
        {
            return null;
        }

        try
        {
            var vertexPrograms
                = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: vertex.Container.Bytes));

            var pixelPrograms
                = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: pixel.Container.Bytes));

            return vertexPrograms is [var vertexProgram]
                && SeparableFilterCompiler.MatchesVertex(program: vertexProgram)
                && pixelPrograms is [var pixelProgram]
                    ? SeparableFilterCompiler.Translate(program: pixelProgram)
                    : null;
        }
        catch (Exception exception) when (exception is InvalidDataException
                                              or ArgumentException
                                              or OverflowException
                                              or NotSupportedException)
        {
            return null;
        }
    }

    private static bool TryRecordSeparableFilter(
        nint list,
        RecordedCommandState state,
        uint vertices,
        uint instances,
        uint first,
        uint firstInstance)
    {
        const uint triangleList = (uint)D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST;

        if (vertices != 3
            || instances != 1
            || first != 0
            || firstInstance != 0
            || state.Topology != triangleList
            || state.Targets.Length != 1
            || state.Depth.HasValue
            || state.Vertices.Count != 0
            || state.Graphics.Tables.Count != 1
            || state.Graphics.Constants.Count != 0
            || state.Graphics.Views.Count != 0)
        {
            return false;
        }

        GraphicsPipelineMetadata? metadata;

        lock (PipelineGate)
        {
            _ = GraphicsPipelines.TryGetValue(
                key: state.Pipeline,
                value: out metadata);
        }

        if (metadata is null
            || FilterPrograms.GetValue(
                        key: metadata,
                        createValueCallback: static value =>
                            new StrongBox<SeparableFilterProgram?>(value: PrepareSeparableFilter(metadata: value)))
                    .Value is not
                { } program)
        {
            return false;
        }

        if (_host == null
            || Host(value: list) == 0
            || *(uint*)(list + 0x10) != 0
            || metadata.Root != state.Graphics.Signature
            || state.Viewports is not [var viewport]
            || state.Scissors is not [var scissor]
            || !HasFullFilterCoverage(
                viewport: viewport,
                scissor: scissor)
            || state.HostViews.Count > MaximumCommandHostViews - 4
            || state.MemoryBoundaries.Count >= MaximumMemoryOperations
            || !TryReadSingleColorTargetFormat(
                metadata: metadata,
                format: out var format)
            || format is not (FilterSrgb or FilterUnorm)
            || !HasLightingLookupState(
                metadata: metadata,
                format: format))
        {
            return RefuseSeparableFilter(reason: "pipeline state or full mip coverage differs");
        }

        if (!state.Graphics.Tables.TryGetValue(
                key: program.Image.Slot,
                value: out var table)
            || !TryBufferInitializationHandle(
                table: table,
                binding: program.Image,
                handle: out var imageHandle)
            || !TryBufferInitializationHandle(
                table: table,
                binding: program.Taps,
                handle: out var taps)
            || !TryBufferInitializationHandle(
                table: table,
                binding: program.Parameters,
                handle: out var parameters)
            || !TryGetTextureSource(
                state: state,
                handle: imageHandle,
                source: out var source)
            || source == null
            || !TryGetFilterSourceMip(
                source: source,
                mip: out var sourceMip)
            || MaterializeHostResource(
                value: source.Resource,
                host: out var sourceHost)
            < 0
            || sourceHost == 0)
        {
            return RefuseSeparableFilter(reason: "native descriptor table or source mip unavailable");
        }

        Span<ColorPassAttachment> targets = stackalloc ColorPassAttachment[1];

        if (!TryResolveColorPassAttachments(
                list: list,
                handles: state.Targets,
                formats: [(DXGI_FORMAT)format],
                width: (uint)viewport.Width,
                height: (uint)viewport.Height,
                excludedSource: sourceHost,
                excludedDepth: 0,
                attachments: targets,
                allowMipViews: true))
        {
            return RefuseSeparableFilter(reason: "destination mip view unavailable or aliases source host resource");
        }

        var target = targets[index: 0];
        var from = (ResourceObject*)source.Resource;
        var to = (ResourceObject*)target.Resource;

        if (!ResourceFootprint(
                description: from->Description,
                info: out var sourceFootprint)
            || !ResourceFootprint(
                description: to->Description,
                info: out var targetFootprint)
            || !MaximumDepthDisjointVirtualRanges(
                a: from->Address,
                aBytes: sourceFootprint.Size,
                b: to->Address,
                bBytes: targetFootprint.Size))
        {
            return RefuseSeparableFilter(reason: "source and target virtual extents are not disjoint");
        }

        if (!TryProveTextureTransferBacking(
                source: from,
                destination: to,
                proof: out var backing,
                reason: out var reason,
                allowPrivateDestination: true))
        {
            return RefuseSeparableFilter(reason: reason);
        }

        var pipeline = FilterPipelines.Acquire(
            metadata: metadata,
            state: state);

        if (pipeline is null)
        {
            pipeline = CreateSeparableFilterPipeline(
                metadata: metadata,
                program: program,
                format: format);

            if (pipeline is null)
            {
                return RefuseSeparableFilter(reason: "translated host pipeline creation failed");
            }

            state.HostViews.Add(item: pipeline.Root);
            state.HostViews.Add(item: pipeline.State);

            FilterPipelines.Publish(
                metadata: metadata,
                value: pipeline);
        }

        state.RetainObject(value: source.Resource);
        state.RetainObject(value: target.Resource);

        var retainedTaps = RetainFilterTapSource(
            state: state,
            handle: taps);

        var draw = new SeparableFilterDraw(
            Pipeline: pipeline,
            Source: new PlanarColorTextureBinding(
                Source: source,
                Host: sourceHost),
            SourceMip: sourceMip,
            Target: target,
            Taps: taps,
            RetainedTaps: retainedTaps,
            Parameters: parameters,
            Backing: backing,
            Viewport: viewport,
            Scissor: scissor);

        SealMemoryBoundary(
            self: list,
            state: state,
            write: null,
            wait: null,
            copy: new DeferredCopy(
                Destination: 0,
                Source: 0,
                Size: 0,
                SeparableFilter: draw));

        TraceGraphicsSuccess(
            message: $"[graphics] IRX-SEPARABLE-FILTER RECORDED: inputMip={sourceMip}; "
            + $"outputSubresource={target.Subresource}; stepOffset={program.StepOffset}.");

        return true;
    }

    private static bool TryGetFilterSourceMip(
        TextureSource source,
        out uint mip)
    {
        mip = 0;
        var resource = (ResourceObject*)source.Resource;

        if (source.Description is not { Length: 40 } bytes
            || resource->Description is not { Dimension: 3, DepthOrArraySize: 1, SampleCount: 1, SampleQuality: 0 })
        {
            return false;
        }

        var view = MemoryMarshal.Read<D3D12_SHADER_RESOURCE_VIEW_DESC>(source: bytes);
        mip = view.Anonymous.Texture2D.MostDetailedMip;

        return view is
            {
                Format: DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM or DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM_SRGB,
                ViewDimension: D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
                Shader4ComponentMapping: DefaultFilterComponentMapping
            }
            && view.Anonymous.Texture2D.MipLevels == 1
            && view.Anonymous.Texture2D.PlaneSlice == 0
            && view.Anonymous.Texture2D.ResourceMinLODClamp == 0
            && mip < resource->Description.MipLevels;
    }

    private static bool HasFullFilterCoverage(
        in D3D12_VIEWPORT viewport,
        in RECT scissor)
    {
        return viewport.TopLeftX == 0
            && viewport.TopLeftY == 0
            && viewport.MinDepth == 0
            && viewport.MaxDepth == 1
            && viewport.Width is >= 1 and <= FilterMaximumExtent
            && viewport.Height is >= 1 and <= FilterMaximumExtent
            && scissor.left == 0
            && scissor.top == 0
            && viewport.Width == scissor.right
            && viewport.Height == scissor.bottom;
    }

    private static bool RefuseSeparableFilter(
        string reason)
    {
        Console.Error.WriteLine(value: $"[graphics] IRX-SEPARABLE-FILTER refused: {reason}.");

        return false;
    }

    private static SeparableFilterPipeline? CreateSeparableFilterPipeline(
        GraphicsPipelineMetadata metadata,
        SeparableFilterProgram program,
        uint format)
    {
        var vertex = CompileHostShader(
            source: LightingLookupCompiler.VertexSource,
            profile: "vs_5_1",
            report: Console.Error);

        var pixel = CompileHostShader(
            source: program.PixelSource,
            profile: "ps_5_1",
            report: Console.Error);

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
            if (SerializeWorkbenchRoot(
                    description: &signature,
                    blob: &blob,
                    errors: &errors)
                < 0
                || blob == 0)
            {
                return null;
            }

            var bytes = ReadShaderBlob(
                blob: blob,
                limit: MaximumRootSignatureBytes);

            var id = RootSignatureId;

            fixed (byte* data = bytes)
            {
                if (CreateWorkbenchRootSignature(
                        nodes: 0,
                        data: data,
                        size: (nuint)bytes.Length,
                        iid: &id,
                        root: &root)
                    < 0
                    || root == null)
                {
                    return null;
                }
            }

            var pipeline = CreatePipelineCandidate(
                root: root,
                vertexShader: vertex,
                pixelShader: pixel,
                pipeline: metadata,
                report: Console.Error,
                allowDepthless: true,
                colorFormat: format);

            if (pipeline == 0)
            {
                return null;
            }

            var result = new SeparableFilterPipeline(
                Root: (nint)root,
                State: pipeline,
                Program: program);

            root = null;

            return result;
        }
        finally
        {
            ReleaseHostObject(value: (nint)root);
            ReleaseHostObject(value: errors);
            ReleaseHostObject(value: blob);
        }
    }

    private static void ExecuteSeparableFilter(
        nint queue,
        SeparableFilterDraw draw)
    {
        var target = draw.Target;
        var source = draw.Source.Source;

        if (!IsTextureSourceCurrent(source: source)
            || !IsResource(value: target.Resource)
            || ((ResourceObject*)source.Resource)->HostResource != draw.Source.Host
            || ((ResourceObject*)target.Resource)->Generation != target.ResourceGeneration
            || ((ResourceObject*)target.Resource)->HostResource != target.Host
            || (draw.Backing is { } proof
                && !IsTextureTransferBackingCurrent(
                    source: (ResourceObject*)source.Resource,
                    destination: (ResourceObject*)target.Resource,
                    proof: proof)))
        {
            throw new InvalidOperationException(message: "Filter resource view or backing changed before submission.");
        }

        if (!CheckDecorationDestination(
                resource: target.Resource,
                subresource: target.Subresource,
                queue: queue,
                diagnostic: out var _))
        {
            throw new InvalidOperationException(message: "Filter destination is unavailable.");
        }

        if (!TryReadDecorationProducer(
                resource: source.Resource,
                subresource: draw.SourceMip,
                queue: queue,
                diagnostic: out var diagnostic))
        {
            if (TryOmitUnavailableProducer(
                    family: "SeparableFilterSource",
                    reason: "source mip is not ready on this queue"))
            {
                return;
            }

            throw new InvalidOperationException(message: "Filter source mip is not ready on this queue.");
        }

        Span<byte> upload = stackalloc byte[SeparableFilterProgram.HostUploadBytes];
        upload.Clear();

        if (!TryGatherFilterUpload(
                draw: draw,
                upload: upload,
                count: out var count,
                reason: out var failure))
        {
            var reason
                = $"Filter input contract refused: {failure}; stepOffset={draw.Pipeline.Program.StepOffset}; inputMip={draw.SourceMip}; outputSubresource={target.Subresource}.";

            if (TrySkipUnsubmittedGraphicsWork(
                    operation: "SeparableFilter",
                    reason: reason))
            {
                return;
            }

            throw new InvalidOperationException(message: reason);
        }

        using var utility = AcquireUtilityContext(
            uploadBytes: SeparableFilterProgram.HostUploadBytes,
            descriptorCount: 1);

        MapPlanarColorUpload(
            host: utility.Upload,
            snapshot: upload);

        var heap = (ID3D12DescriptorHeap*)utility.Heap;

        WriteHostTextureShaderView(
            source: source,
            host: draw.Source.Host,
            handle: heap->GetCPUDescriptorHandleForHeapStart());

        var commands = (ID3D12GraphicsCommandList*)utility.List;
        var viewport = draw.Viewport;
        var scissor = draw.Scissor;

        TransitionHostResource(
            list: utility.List,
            resource: draw.Source.Host,
            before: ColorPassCommonState,
            after: FilterReadState,
            subresource: draw.SourceMip);

        commands->SetDescriptorHeaps(
            NumDescriptorHeaps: 1,
            ppDescriptorHeaps: &heap);

        commands->SetGraphicsRootSignature(pRootSignature: (ID3D12RootSignature*)draw.Pipeline.Root);
        commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)draw.Pipeline.State);

        commands->SetGraphicsRootDescriptorTable(
            RootParameterIndex: 0,
            BaseDescriptor: heap->GetGPUDescriptorHandleForHeapStart());

        commands->SetGraphicsRootConstantBufferView(
            RootParameterIndex: 1,
            BufferLocation: ((ID3D12Resource*)utility.Upload)->GetGPUVirtualAddress());

        commands->IASetPrimitiveTopology(PrimitiveTopology: D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);

        commands->RSSetViewports(
            NumViewports: 1,
            pViewports: &viewport);

        commands->RSSetScissorRects(
            NumRects: 1,
            pRects: &scissor);

        BindColorPassAttachments(
            list: utility.List,
            attachments: [target],
            depth: null);

        commands->DrawInstanced(
            VertexCountPerInstance: 3,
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
            resource: target.Host,
            before: ColorPassTargetState,
            after: ColorPassCommonState,
            subresource: target.Subresource);

        TransitionHostResource(
            list: utility.List,
            resource: draw.Source.Host,
            before: FilterReadState,
            after: ColorPassCommonState,
            subresource: draw.SourceMip);

        utility.SubmitAndWait(queue: queue);

        if (diagnostic)
        {
            MarkDecorationDiagnosticWrite(
                queue: queue,
                resource: target.Resource,
                subresource: target.Subresource);
        }
        else
        {
            PublishCompleteColorMip(
                queue: queue,
                resource: target.Resource,
                mip: target.Subresource);
        }

        Interlocked.Increment(location: ref _draws);

        TraceGraphicsSuccess(
            message: $"[graphics] IRX-SEPARABLE-FILTER COMPLETED: inputMip={draw.SourceMip}; "
            + $"outputSubresource={target.Subresource}; taps={count}; diagnostic={diagnostic}.");
    }
}
