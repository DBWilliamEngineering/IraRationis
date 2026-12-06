// /*
//  * @file PlanarColorRecording.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\PlanarColor\PlanarColorRecording.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Diagnostics.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static bool TryRecordPlanarColorGuestDraw(
        nint self,
        uint vertices,
        uint instances,
        uint first,
        uint firstInstance)
    {
        using var stageTiming = BeginTiming(stage: GraphicsStage.RecordTexture);

        var state = StateFor(self: self);

        GraphicsPipelineMetadata? metadata;

        lock (PipelineGate)
        {
            _ = GraphicsPipelines.TryGetValue(
                key: state.Pipeline,
                value: out metadata);
        }

        if (metadata == null)
        {
            return false;
        }

        var srgbTexture = IsSrgbTextureStrip(metadata: metadata);

        if (!ExecuteGuestVertexFetch
            || _host == null
            || Host(value: self) == 0
            || *(uint*)(self + 0x10) != 0
            || vertices is < 3 or > PlanarColorVertexRange.MaximumVertices
            || instances != 1
            || firstInstance != 0
            || state.Topology != TriangleStripTopology
            || state.Viewports is not { Length: 1 }
            || state.Scissors is not { Length: 1 }
            || state.Targets.Length != 1
            || (state.Depth.HasValue && !srgbTexture)
            || state.Vertices.Count != 1
            || !state.Vertices.TryGetValue(
                key: 0,
                value: out var vertex)
            || state.Graphics.Tables.Count != 1
            || !state.Graphics.Tables.TryGetValue(
                key: 0,
                value: out var table)
            || state.Graphics.Views.Count != 0
            || state.Graphics.Constants.Count != 0)
        {
            return RejectPlanarColorDraw(
                reason: "requires a supported triangle strip, one vertex stream/table, and compatible depth state");
        }

        if (!PlanarColorVertexRange.TryPlan(
                vertices: vertices,
                first: first,
                stride: vertex.FormatOrStride,
                address: vertex.Address,
                available: vertex.Size,
                prefix: PlanarColorVertexOffset,
                used: state.UploadBytes,
                budget: UploadBudget,
                source: out var vertexAddress,
                bytes: out var vertexBytes,
                capacity: out var capacity)
            || table == 0
            || table > (ulong)nint.MaxValue - 0xD0
            || state.MemoryBoundaries.Count > MaximumMemoryOperations - 2
            || state.HostViews.Count > MaximumCommandHostViews - 5)
        {
            return RejectPlanarColorDraw(reason: "vertex extent, descriptor table, or command budget invalid");
        }

        var pipeline = GetPlanarColorPipeline(
            state: state,
            metadata: metadata,
            srgbTexture: srgbTexture);

        if (pipeline == null)
        {
            return RejectPlanarColorDraw(reason: "verified host shader pipeline unavailable");
        }

        if (!TryGetPlanarColorSources(
                state: state,
                table: table,
                srgbTexture: srgbTexture,
                transform: out var transform,
                textures: out var textures)
            || transform == null)
        {
            return false;
        }

        if (!TryResolveClear(
                self: self,
                handle: state.Targets[0],
                kind: 20,
                host: out var color,
                cpuHandle: out var renderTargetView,
                viewFormat: out var colorFormat,
                guestResource: out var target,
                reportFailure: true))
        {
            return RejectPlanarColorDraw(reason: "could not resolve a compatible native render target view");
        }

        // CreatePipelineCandidate accepts exactly one UNORM RTV for this PSO.
        // Keep the typed view check; the backing allocation may be typeless.
        if (colorFormat != HostTextureViewFormats.Rgba8Unorm)
        {
            return RejectPlanarColorDraw(reason: $"RTV format {colorFormat} does not match the UNORM pipeline");
        }

        if (textures.Any(predicate: binding => binding.Host == color))
        {
            return RejectPlanarColorDraw(reason: "a sampled texture aliases the host render target");
        }

        var targetDescription = ((ResourceObject*)target)->Description;

        TraceGraphicsSuccess(
            message: $"[graphics] planar-color target RESOLVED: guestFormat={targetDescription.Format}; "
            + $"hostFormat={HostTextureViewFormats.BackingFormat(guest: targetDescription)}; viewFormat={colorFormat}.");

        return RecordPlanarColorBindings(
            self: self,
            state: state,
            pipeline: pipeline,
            transform: transform,
            textures: textures,
            table: table,
            vertex: vertexAddress,
            vertexBytes: vertexBytes,
            capacity: capacity,
            color: color,
            renderTargetView: renderTargetView,
            target: target);
    }

    private static bool RecordPlanarColorBindings(
        nint self,
        RecordedCommandState state,
        PlanarColorPipeline pipeline,
        TextureSource transform,
        PlanarColorTextureBinding[] textures,
        ulong table,
        ulong vertex,
        int vertexBytes,
        int capacity,
        nint color,
        nuint renderTargetView,
        nint target)
    {
        nint upload = 0;
        nint heap = 0;

        try
        {
            var heapDescription = new DescriptorHeapDescription { Kind = 0, Count = 4, Flags = 1 };
            var heapId = DescriptorHeapId;
            var hostDevice = (nint)_host;

            var resultCode =
                ((delegate* unmanaged[Stdcall]<nint, DescriptorHeapDescription*, Guid*, nint*, int>)Slot(
                    value: hostDevice,
                    index: 14))(
                    hostDevice,
                    &heapDescription,
                    &heapId,
                    &heap);

            if (resultCode < 0 || heap == 0)
            {
                return RejectPlanarColorDraw(reason: $"shader-visible descriptor heap HRESULT=0x{resultCode:X8}");
            }

            WritePlanarColorViews(
                heap: heap,
                textures: textures,
                srgbTexture: pipeline.SrgbTexture);

            resultCode = CreateHostResource(
                description: HostBufferDescription(bytes: (ulong)capacity),
                heapKind: 2,
                state: GenericRead,
                output: &upload);

            if (resultCode < 0 || upload == 0)
            {
                return RejectPlanarColorDraw(reason: $"vertex and constant upload HRESULT=0x{resultCode:X8}");
            }

            var gpuAddress = ((ID3D12Resource*)upload)->GetGPUVirtualAddress();
            var descriptors = ((ID3D12DescriptorHeap*)heap)->GetGPUDescriptorHandleForHeapStart();

            if (gpuAddress == 0 || (gpuAddress & 255UL) != 0 || descriptors.ptr == 0)
            {
                return RejectPlanarColorDraw(reason: "invalid host upload or descriptor address");
            }

            var deferred = new PlanarColorDrawUpload(
                transform: transform,
                textures: textures,
                table: table,
                vertex: vertex,
                vertexBytes: vertexBytes,
                capacity: capacity,
                host: upload,
                target: target,
                targetGeneration: ((ResourceObject*)target)->Generation,
                srgbTexture: pipeline.SrgbTexture);

            state.HostViews.Add(item: upload);

            upload = 0;

            state.HostViews.Add(item: heap);

            var nativeHeap = heap;

            heap = 0;

            state.UploadBytes += (ulong)capacity;

            SealMemoryBoundary(
                self: self,
                state: state,
                write: null,
                wait: null,
                planarColor: new PlanarColorDrawBoundary(
                    Upload: deferred,
                    Complete: false));

            RecordPlanarColorCommands(
                self: self,
                pipeline: pipeline,
                textures: textures,
                heap: nativeHeap,
                gpuAddress: gpuAddress,
                descriptors: descriptors,
                vertexBytes: (uint)vertexBytes,
                color: color,
                renderTargetView: renderTargetView);

            SealMemoryBoundary(
                self: self,
                state: state,
                write: null,
                wait: null,
                planarColor: new PlanarColorDrawBoundary(
                    Upload: deferred,
                    Complete: true));

            if (pipeline.SrgbTexture)
            {
                TraceGraphicsSuccess(
                    message:
                    $"[graphics] srgb-texture-strip RECORDED: vertices={vertexBytes / 24}; textures=1; depthInactive=True; awaiting submission.");
            }
            else
            {
                TraceGraphicsSuccess(
                    message:
                    $"[graphics] planar-color RECORDED: vertices={vertexBytes / 24}; planes=3; lookupView={textures.Length == 4}; awaiting submission.");
            }

            return true;
        }
        finally
        {
            if (upload != 0)
            {
                _ = HostRelease(value: upload);
            }

            if (heap != 0)
            {
                _ = HostRelease(value: heap);
            }
        }
    }

    private static void RecordPlanarColorCommands(
        nint self,
        PlanarColorPipeline pipeline,
        PlanarColorTextureBinding[] textures,
        nint heap,
        ulong gpuAddress,
        D3D12_GPU_DESCRIPTOR_HANDLE descriptors,
        uint vertexBytes,
        nint color,
        nuint renderTargetView)
    {
        var list = Host(value: self);
        var commands = (ID3D12GraphicsCommandList*)list;
        var nativeHeap = (ID3D12DescriptorHeap*)heap;
        var colorView = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = renderTargetView };

        var vertexView = new D3D12_VERTEX_BUFFER_VIEW
        {
            BufferLocation = gpuAddress + PlanarColorVertexOffset,
            SizeInBytes = vertexBytes,
            StrideInBytes = 24
        };

        TransitionHostResource(
            list: list,
            resource: color,
            before: 0,
            after: 4);

        TransitionPlanarColorTextures(
            list: list,
            textures: textures,
            before: 0,
            after: 0x80);

        commands->SetDescriptorHeaps(
            NumDescriptorHeaps: 1,
            ppDescriptorHeaps: &nativeHeap);

        commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)pipeline.Pipeline);
        commands->SetGraphicsRootSignature(pRootSignature: (ID3D12RootSignature*)pipeline.Root);

        commands->SetGraphicsRootConstantBufferView(
            RootParameterIndex: 0,
            BufferLocation: gpuAddress);

        commands->SetGraphicsRootConstantBufferView(
            RootParameterIndex: 1,
            BufferLocation: gpuAddress + 256);

        commands->SetGraphicsRootConstantBufferView(
            RootParameterIndex: 2,
            BufferLocation: gpuAddress + 512);

        commands->SetGraphicsRootDescriptorTable(
            RootParameterIndex: 3,
            BaseDescriptor: descriptors);

        commands->IASetVertexBuffers(
            StartSlot: 0,
            NumViews: 1,
            pViews: &vertexView);

        commands->OMSetRenderTargets(
            NumRenderTargetDescriptors: 1,
            pRenderTargetDescriptors: &colorView,
            RTsSingleHandleToDescriptorRange: false,
            pDepthStencilDescriptor: null);

        RecordHostGpuCommand(
            self: self,
            operation: "planar-color triangle-strip DrawInstanced");

        commands->DrawInstanced(
            VertexCountPerInstance: vertexBytes / 24,
            InstanceCount: 1,
            StartVertexLocation: 0,
            StartInstanceLocation: 0);

        commands->OMSetRenderTargets(
            NumRenderTargetDescriptors: 0,
            pRenderTargetDescriptors: null,
            RTsSingleHandleToDescriptorRange: false,
            pDepthStencilDescriptor: null);

        TransitionPlanarColorTextures(
            list: list,
            textures: textures,
            before: 0x80,
            after: 0);

        TransitionHostResource(
            list: list,
            resource: color,
            before: 4,
            after: 0);
    }
}
