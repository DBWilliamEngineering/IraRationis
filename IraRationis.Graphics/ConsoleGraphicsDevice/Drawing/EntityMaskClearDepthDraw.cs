// /*
//  * @file EntityMaskClearDepthDraw.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\EntityMaskClearDepthDraw.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file EntityMaskClearDepthDraw.cs
 * @description Records the verified fullscreen EntityMask color-clear and depth-copy draw.
 * @author Damon William
 * @date 2026-11-29
 */

using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const uint EntityMaskSourceTable = 1;

    private const uint EntityMaskSingleChannelFormat = (uint)DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT;

    private const uint EntityMaskColorWrites = 0b111;

    private const uint EntityMaskDepthWriteState = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE;

    private const uint EntityMaskShaderReadState =
        (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;

    private static readonly Lazy<(nint Root, nint Pipeline)> EntityMaskHostPipeline = new(
        valueFactory: () =>
            TryCreateEntityMaskHostPipeline(
                root: out var root,
                pipeline: out var pipeline)
                ? (root, pipeline)
                : default((nint root, nint pipeline)));

    private static long _entityMaskPipelineBindings;

    private static long _entityMaskDrawRecords;

    private static void TraceEntityMaskPipelineBinding(
        nint self,
        nint pipeline)
    {
        if (!IndexedUiSourceTraceEnabled || pipeline == 0)
        {
            return;
        }

        lock (PipelineGate)
        {
            if (!GraphicsPipelines.TryGetValue(
                    key: pipeline,
                    value: out var metadata)
                || !metadata.EntityMaskClearDepth)
            {
                return;
            }
        }

        var count = Interlocked.Increment(location: ref _entityMaskPipelineBindings);

        if (count <= 8 || (count & (count - 1)) == 0)
        {
            Console.Error.WriteLine(
                value:
                $"[graphics] EntityMask pipeline BOUND: count={count}; list=0x{self:X}; pipeline=0x{pipeline:X}.");
        }
    }

    private static bool TryRecordEntityMaskClearDepth(
        nint self,
        RecordedCommandState state,
        uint vertices,
        uint instances,
        uint first,
        uint firstInstance)
    {
        lock (PipelineGate)
        {
            if (!GraphicsPipelines.TryGetValue(
                    key: state.Pipeline,
                    value: out var metadata)
                || !metadata.EntityMaskClearDepth)
            {
                return false;
            }

            if (metadata.Root != state.Graphics.Signature)
            {
                return RejectEntityMaskDraw(
                    reason: $"root mismatch: expected=0x{metadata.Root:X}; actual=0x{state.Graphics.Signature:X}");
            }
        }

        if (_host == null
            || Host(value: self) == 0
            || *(uint*)(self + 0x10) != 0
            || state.Topology != 4
            || vertices != TriangleIndexCount
            || instances != 1
            || first != 0
            || firstInstance != 0
            || state.Targets.Length != EntityMaskHostColorTargetCount
            || state.Depth is not { } depth
            || state.Viewports is not [var viewport]
            || state.Scissors is not [var scissor]
            || state.Stencil is > byte.MaxValue
            || state.MemoryBoundaries.Count >= MaximumMemoryOperations
            || state.HostViews.Count > MaximumCommandHostViews - (EntityMaskHostColorTargetCount + 2))
        {
            return RejectEntityMaskDraw(reason: "draw dimensions or attachments");
        }

        if (!state.Graphics.Tables.TryGetValue(
                key: EntityMaskSourceTable,
                value: out var sourceTable)
            || !TryGetTextureSource(
                state: state,
                handle: sourceTable,
                source: out var source)
            || source == null
            || !TryGetEntityMaskSourcePlane(
                source: source,
                plane: out var depthPlane))
        {
            return RejectEntityMaskDraw(reason: "table 1 depth source view");
        }

        if (!TryResolveClear(
                self: self,
                handle: depth,
                kind: 21,
                host: out var depthHost,
                cpuHandle: out var depthView,
                viewFormat: out var depthFormat,
                guestResource: out var depthResource,
                reportFailure: true)
            || depthFormat != (uint)EntityMaskHostDepthFormat)
        {
            return RejectEntityMaskDraw(reason: "depth attachment view");
        }

        var depthDescription = ((ResourceObject*)depthResource)->Description;

        if (!IsFullEntityMaskDraw(
                attachment: depthDescription,
                viewport: viewport,
                scissor: scissor))
        {
            return RejectEntityMaskDraw(reason: "viewport or scissor does not fully cover the depth attachment");
        }

        state.RetainObject(value: source.Resource);

        if (MaterializeHostResource(
                value: source.Resource,
                host: out var sourceHost)
            < 0
            || sourceHost == 0
            || sourceHost == depthHost)
        {
            return RejectEntityMaskDraw(reason: "depth source backing");
        }

        Span<ColorPassAttachment> attachments = stackalloc ColorPassAttachment[EntityMaskHostColorTargetCount];

        if (!TryResolveColorPassAttachments(
                list: self,
                handles: state.Targets,
                formats: EntityMaskColorFormats,
                width: depthDescription.Width,
                height: depthDescription.Height,
                excludedSource: sourceHost,
                excludedDepth: depthHost,
                attachments: attachments,
                allowMipViews: false))
        {
            return RejectEntityMaskDraw(reason: "color target format, extent or alias");
        }

        var pipeline = EntityMaskHostPipeline.Value;

        if (pipeline.Root == 0 || pipeline.Pipeline == 0)
        {
            return RejectEntityMaskDraw(reason: "host pipeline creation");
        }

        var heap = (nint)0;

        try
        {
            if (!CreateIndexedUiHeap(
                    kind: 0,
                    count: 1,
                    heap: out heap))
            {
                return RejectEntityMaskDraw(reason: "source descriptor heap");
            }

            var resourceHeap = (ID3D12DescriptorHeap*)heap;
            var descriptor = resourceHeap->GetCPUDescriptorHandleForHeapStart();
            var gpu = resourceHeap->GetGPUDescriptorHandleForHeapStart();

            if (descriptor.ptr == 0 || gpu.ptr == 0)
            {
                return RejectEntityMaskDraw(reason: "source descriptor handles");
            }

            WriteHostTextureShaderView(
                source: source,
                host: sourceHost,
                handle: descriptor);

            state.HostViews.Add(item: heap);
            heap = 0;

            var binding = new PlanarColorTextureBinding(
                Source: source,
                Host: sourceHost,
                DepthPlaneSubresource: depthPlane);

            SealMemoryBoundary(
                self: self,
                state: state,
                write: null,
                wait: null,
                entityMaskInput: binding);

            var list = Host(value: self);
            var commands = (ID3D12GraphicsCommandList*)list;
            var dsv = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = depthView };

            TransitionHostResource(
                list: list,
                resource: sourceHost,
                before: 0,
                after: EntityMaskShaderReadState,
                subresource: depthPlane ?? uint.MaxValue);

            TransitionHostResource(
                list: list,
                resource: depthHost,
                before: 0,
                after: EntityMaskDepthWriteState);

            commands->SetDescriptorHeaps(
                NumDescriptorHeaps: 1,
                ppDescriptorHeaps: &resourceHeap);

            commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)pipeline.Pipeline);
            commands->SetGraphicsRootSignature(pRootSignature: (ID3D12RootSignature*)pipeline.Root);

            commands->SetGraphicsRootDescriptorTable(
                RootParameterIndex: 0,
                BaseDescriptor: gpu);

            commands->OMSetStencilRef(StencilRef: state.Stencil ?? 0);

            BindColorPassAttachments(
                list: list,
                attachments: attachments,
                depth: &dsv);

            RecordHostGpuCommand(
                self: self,
                operation: "EntityMask clear and depth-copy draw");

            commands->DrawInstanced(
                VertexCountPerInstance: vertices,
                InstanceCount: 1,
                StartVertexLocation: 0,
                StartInstanceLocation: 0);

            FinishColorPassAttachments(
                list: list,
                state: state,
                attachments: attachments,
                writableSlots: EntityMaskColorWrites);

            TransitionHostResource(
                list: list,
                resource: depthHost,
                before: EntityMaskDepthWriteState,
                after: 0);

            TransitionHostResource(
                list: list,
                resource: sourceHost,
                before: EntityMaskShaderReadState,
                after: 0,
                subresource: depthPlane ?? uint.MaxValue);

            state.RecordAttachmentWrite(resource: depthResource);

            if (IndexedUiSourceTraceEnabled)
            {
                var count = Interlocked.Increment(location: ref _entityMaskDrawRecords);

                if (count <= 8 || (count & (count - 1)) == 0)
                {
                    Console.Error.WriteLine(
                        value: $"[graphics] EntityMask draw RECORDED: count={count}; list=0x{self:X}; "
                        + $"segment={state.MemoryBoundaries.Count}; source=0x{((ResourceObject*)source.Resource)->Address:X}; "
                        + $"rt0=0x{((ResourceObject*)attachments[index: 0].Resource)->Address:X}; "
                        + $"rt1=0x{((ResourceObject*)attachments[index: 1].Resource)->Address:X}; "
                        + $"rt2=0x{((ResourceObject*)attachments[index: 2].Resource)->Address:X}; "
                        + $"depth=0x{((ResourceObject*)depthResource)->Address:X}.");
                }
            }

            TraceGraphicsSuccess(
                message:
                $"[graphics] Recorded EntityMask clear and depth-copy draw: extent={depthDescription.Width}x{depthDescription.Height}.");

            return true;
        }
        finally
        {
            ReleaseHostObject(value: heap);
        }
    }

    private static bool TryGetEntityMaskSourcePlane(
        TextureSource source,
        out uint? plane)
    {
        plane = null;
        var description = ((ResourceObject*)source.Resource)->Description;

        if (HostTextureViewFormats.TryGetDepthPlaneShaderView(
                storage: description,
                descriptor: source.Description,
                viewFormat: out var format))
        {
            plane = HostTextureViewFormats.DepthPlaneSubresource;
        }
        else if (!TryGetTextureView(
                     source: source,
                     viewFormat: out format)
                 || format != EntityMaskSingleChannelFormat)
        {
            return false;
        }

        return SupportsHostTextureAccess(
            format: format,
            requiredSupport: D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_SAMPLE);
    }

    private static bool IsFullEntityMaskDraw(
        ResourceDescription attachment,
        D3D12_VIEWPORT viewport,
        RECT scissor)
    {
        return IsEntityMaskAttachment(description: attachment)
            && viewport.TopLeftX == 0
            && viewport.TopLeftY == 0
            && viewport.Width == attachment.Width
            && viewport.Height == attachment.Height
            && float.IsFinite(f: viewport.MinDepth)
            && float.IsFinite(f: viewport.MaxDepth)
            && viewport.MinDepth >= 0
            && viewport.MaxDepth <= 1
            && viewport.MinDepth <= viewport.MaxDepth
            && scissor.left <= 0
            && scissor.top <= 0
            && scissor.right >= (long)attachment.Width
            && scissor.bottom >= attachment.Height;
    }

    private static bool IsEntityMaskAttachment(
        ResourceDescription description)
    {
        return description is
        {
            Dimension: 3, Width: > 0 and <= 16_384, Height: > 0 and <= 16_384,
            DepthOrArraySize: 1, MipLevels: 1, SampleCount: 1
        };
    }

    private static bool RejectEntityMaskDraw(
        string reason)
    {
        Console.Error.WriteLine(value: $"[graphics] EntityMask clear and depth-copy draw refused: {reason}.");

        return false;
    }

    private static void PrepareEntityMaskInput(
        nint queue,
        PlanarColorTextureBinding input,
        OrderedTextureUploads? ordered)
    {
        if (!IsTextureSourceCurrent(source: input.Source))
        {
            Environment.FailFast(message: "[graphics] EntityMask depth source changed after recording.");
        }

        PreparePlanarColorTextures(
            queue: queue,
            textures: [input],
            lookupEnabled: false,
            ordered: ordered);
    }
}
