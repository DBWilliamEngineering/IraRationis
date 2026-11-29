/*
 * @file EntityMaskClearDepthDraw.cs
 * @description Records the verified fullscreen EntityMask color-clear and depth-copy draw.
 * @author Damon William
 * @date 2026-11-29
 */

using IraRationis.Graphics.Commands;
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
    private const uint EntityMaskRenderTargetState = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET;
    private const uint EntityMaskDepthWriteState = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE;
    private const uint EntityMaskShaderReadState = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;

    private static readonly Lazy<(nint Root, nint Pipeline)> EntityMaskHostPipeline = new(() =>
        TryCreateEntityMaskHostPipeline(out var root, out var pipeline) ? (root, pipeline) : default);

    private static bool TryRecordEntityMaskClearDepth(nint self, RecordedCommandState state, uint vertices,
        uint instances, uint first, uint firstInstance)
    {
        if (Volatile.Read(ref _cachedEntityMaskShaders) is null)
        {
            return false;
        }

        lock (PipelineGate)
        {
            if (!GraphicsPipelines.TryGetValue(state.Pipeline, out var metadata) || !metadata.EntityMaskClearDepth ||
                metadata.Root != state.Graphics.Signature)
            {
                return false;
            }
        }

        if (_host == null || Host(self) == 0 || *(uint*)(self + 0x10) != 0 || state.Topology != 4 ||
            vertices != TriangleIndexCount || instances != 1 || first != 0 || firstInstance != 0 ||
            state.Targets.Length != EntityMaskHostColorTargetCount || state.Depth is not { } depth ||
            state.Viewports is not [var viewport] || state.Scissors is not [var scissor] || state.Stencil is > byte.MaxValue ||
            state.MemoryBoundaries.Count >= MaximumMemoryOperations ||
            state.HostViews.Count > MaximumCommandHostViews - (EntityMaskHostColorTargetCount + 2))
        {
            return RejectEntityMaskDraw("draw dimensions or attachments");
        }

        if (!state.Graphics.Tables.TryGetValue(EntityMaskSourceTable, out var sourceTable) ||
            !TryGetTextureSource(state, sourceTable, out var source) || source == null ||
            !TryGetEntityMaskSourcePlane(source, out var depthPlane))
        {
            return RejectEntityMaskDraw("table 1 depth source view");
        }

        if (!TryResolveClear(self, depth, 21, out var depthHost, out var depthView, out var depthFormat,
                out var depthResource, true) || depthFormat != (uint)EntityMaskHostDepthFormat)
        {
            return RejectEntityMaskDraw("depth attachment view");
        }

        var depthDescription = ((ResourceObject*)depthResource)->Description;

        if (!IsFullEntityMaskDraw(depthDescription, viewport, scissor))
        {
            return RejectEntityMaskDraw("viewport or scissor does not fully cover the depth attachment");
        }

        state.RetainObject(source.Resource);

        if (MaterializeHostResource(source.Resource, out var sourceHost) < 0 || sourceHost == 0 || sourceHost == depthHost)
        {
            return RejectEntityMaskDraw("depth source backing");
        }

        var renderTargetViews = stackalloc D3D12_CPU_DESCRIPTOR_HANDLE[EntityMaskHostColorTargetCount];
        var renderTargetHosts = stackalloc nint[EntityMaskHostColorTargetCount];
        var renderTargetResources = stackalloc nint[EntityMaskHostColorTargetCount];

        if (!TryResolveEntityMaskColorTargets(self, state, depthDescription, sourceHost, renderTargetViews,
                renderTargetHosts, renderTargetResources) ||
            new ReadOnlySpan<nint>(renderTargetHosts, EntityMaskHostColorTargetCount).Contains(depthHost))
        {
            return RejectEntityMaskDraw("color target format, extent or alias");
        }

        var pipeline = EntityMaskHostPipeline.Value;

        if (pipeline.Root == 0 || pipeline.Pipeline == 0)
        {
            return RejectEntityMaskDraw("host pipeline creation");
        }

        var heap = (nint)0;

        try
        {
            if (!CreateIndexedUiHeap(0, 1, out heap))
            {
                return RejectEntityMaskDraw("source descriptor heap");
            }

            var resourceHeap = (ID3D12DescriptorHeap*)heap;
            var descriptor = resourceHeap->GetCPUDescriptorHandleForHeapStart();
            var gpu = resourceHeap->GetGPUDescriptorHandleForHeapStart();

            if (descriptor.ptr == 0 || gpu.ptr == 0)
            {
                return RejectEntityMaskDraw("source descriptor handles");
            }

            WriteHostTextureShaderView(source, sourceHost, descriptor);
            state.HostViews.Add(heap);
            heap = 0;

            var binding = new PlanarColorTextureBinding(source, sourceHost, depthPlane);
            SealMemoryBoundary(self, state, null, null, entityMaskInput: binding);

            var list = Host(self);
            var commands = (ID3D12GraphicsCommandList*)list;
            var dsv = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = depthView };

            TransitionHostResource(list, sourceHost, 0, EntityMaskShaderReadState, subresource: depthPlane ?? uint.MaxValue);
            TransitionHostResource(list, depthHost, 0, EntityMaskDepthWriteState);

            for (var targetIndex = 0; targetIndex < EntityMaskHostColorTargetCount; targetIndex++)
            {
                TransitionHostResource(list, renderTargetHosts[targetIndex], 0, EntityMaskRenderTargetState);
            }

            commands->SetDescriptorHeaps(1, &resourceHeap);
            commands->SetPipelineState((ID3D12PipelineState*)pipeline.Pipeline);
            commands->SetGraphicsRootSignature((ID3D12RootSignature*)pipeline.Root);
            commands->SetGraphicsRootDescriptorTable(0, gpu);
            commands->OMSetStencilRef(state.Stencil ?? 0);
            commands->OMSetRenderTargets(EntityMaskHostColorTargetCount, renderTargetViews, false, &dsv);
            RecordHostGpuCommand(self, "EntityMask clear and depth-copy draw");
            commands->DrawInstanced(vertices, 1, 0, 0);
            commands->OMSetRenderTargets(0, null, false, null);

            for (var targetIndex = 0; targetIndex < EntityMaskHostColorTargetCount; targetIndex++)
            {
                TransitionHostResource(list, renderTargetHosts[targetIndex], EntityMaskRenderTargetState, 0);
                state.RecordAttachmentWrite(renderTargetResources[targetIndex]);
            }

            TransitionHostResource(list, depthHost, EntityMaskDepthWriteState, 0);
            TransitionHostResource(list, sourceHost, EntityMaskShaderReadState, 0, subresource: depthPlane ?? uint.MaxValue);
            state.RecordAttachmentWrite(depthResource);
            TraceGraphicsSuccess($"[graphics] Recorded EntityMask clear and depth-copy draw: extent={depthDescription.Width}x{depthDescription.Height}.");

            return true;
        }
        finally
        {
            ReleaseHostObject(heap);
        }
    }

    private static bool TryGetEntityMaskSourcePlane(TextureSource source, out uint? plane)
    {
        plane = null;
        var description = ((ResourceObject*)source.Resource)->Description;

        if (HostTextureViewFormats.TryGetDepthPlaneShaderView(description, source.Description, out var format))
        {
            plane = HostTextureViewFormats.DepthPlaneSubresource;
        }
        else if (!TryGetTextureView(source, out format) || format != EntityMaskSingleChannelFormat)
        {
            return false;
        }

        return SupportsHostTextureAccess(format, D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_SAMPLE);
    }

    private static bool TryResolveEntityMaskColorTargets(nint self, RecordedCommandState state, ResourceDescription depth,
        nint sourceHost, D3D12_CPU_DESCRIPTOR_HANDLE* views, nint* hosts, nint* resources)
    {
        var formats = EntityMaskColorFormats;

        for (var targetIndex = 0; targetIndex < formats.Length; targetIndex++)
        {
            if (!TryResolveClear(self, state.Targets[targetIndex], 20, out var host, out var view, out var format,
                    out var resource, true) || format != (uint)formats[targetIndex] || host == sourceHost ||
                new ReadOnlySpan<nint>(hosts, targetIndex).Contains(host))
            {
                return false;
            }

            var description = ((ResourceObject*)resource)->Description;

            if (!IsEntityMaskAttachment(description) || description.Width != depth.Width || description.Height != depth.Height)
            {
                return false;
            }

            hosts[targetIndex] = host;
            resources[targetIndex] = resource;
            views[targetIndex] = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = view };
        }

        return true;
    }

    private static bool IsFullEntityMaskDraw(ResourceDescription attachment, D3D12_VIEWPORT viewport, RECT scissor)
    {
        return IsEntityMaskAttachment(attachment) && viewport.TopLeftX == 0 && viewport.TopLeftY == 0 &&
               viewport.Width == (float)attachment.Width && viewport.Height == attachment.Height &&
               float.IsFinite(viewport.MinDepth) && float.IsFinite(viewport.MaxDepth) &&
               viewport.MinDepth >= 0 && viewport.MaxDepth <= 1 && viewport.MinDepth <= viewport.MaxDepth &&
               scissor.left <= 0 && scissor.top <= 0 && scissor.right >= (long)attachment.Width &&
               scissor.bottom >= attachment.Height;
    }

    private static bool IsEntityMaskAttachment(ResourceDescription description)
    {
        return description is { Dimension: 3, Width: > 0 and <= 16_384, Height: > 0 and <= 16_384,
            DepthOrArraySize: 1, MipLevels: 1, SampleCount: 1 };
    }

    private static bool RejectEntityMaskDraw(string reason)
    {
        Console.Error.WriteLine($"[graphics] EntityMask clear and depth-copy draw refused: {reason}.");

        return false;
    }

    private static void PrepareEntityMaskInput(nint queue, PlanarColorTextureBinding input, OrderedTextureUploads? ordered)
    {
        var writer = GetResourceWriterQueue(input.Source.Resource);

        if (IsTextureSourceCurrent(input.Source) &&
            (writer == queue || (writer == 0 && !input.DepthPlaneSubresource.HasValue &&
                                  UploadTextureTexture(queue, input.Source.Resource, input.Host, ordered))))
        {
            return;
        }

        ReportTextureBackingFailure(queue, [input]);
        Environment.FailFast("[graphics] EntityMask depth source requires valid, ordered contents before the draw.");
    }
}
