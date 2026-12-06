// /*
//  * @file VertexFetchGuestDraw.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\VertexFetchGuestDraw.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Diagnostics.Models;
using IraRationis.Graphics.Drawing;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.VertexFetch;
using IraRationis.Shaders.VertexFetch.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int VertexFetchUploadCapacity = 65536;

    private const int VertexFetchUploadPreparedPhase = 1;

    private const int VertexFetchUploadCompletedPhase = 2;

    private const int MaximumCommandHostViews = 16384;

    // Experimental CPU-authoritative source path, not a general VUM implementation.
    // Guest synchronization must protect the source address and its contents until execution.
    private static readonly bool ExecuteGuestVertexFetch =
        Environment.GetEnvironmentVariable(variable: "IRX_EXECUTE_GUEST_DRAW") != "0";

    private static int _vertexFetchExecutionReported;

    // The command state owns all COM references in HostViews until normal list reset/release.
    // Cache entries only borrow those references; weak keys cannot prolong command state lifetime.
    private static readonly ConditionalWeakTable<RecordedCommandState, Dictionary<nint, VertexFetchPipeline>>
        VertexFetchPipelines = new();

    private static readonly NativePipelineCache<GraphicsPipelineMetadata, VertexFetchPipeline>
        SharedVertexFetchPipelines =
            new(
                name: "vertex fetch",
                handles: static value => (value.Root, value.Pipeline));
    private static readonly NativePipelineCache<GraphicsPipelineMetadata, RectanglePipeline> SharedRectanglePipelines =
        new(
            name: "rectangle",
            handles: static value => (value.Root, value.Pipeline));
    private static readonly NativePipelineCache<GraphicsPipelineMetadata, RectanglePipeline> SharedTexturedPipelines =
        new(
            name: "textured rectangle",
            handles: static value => (value.Root, value.Pipeline));
    private static readonly NativePipelineCache<GuestComputePipelineKey, ColorLutPipeline> SharedColorLutPipelines =
        new(
            name: "compute",
            handles: static value => (value.Root, value.Pipeline));

    internal static void RetainHostObject(
        nint value)
    {
        _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(
            value: value,
            index: 1))(value);
    }

    private static bool TryRecordVertexFetchGuestDraw(
        nint self,
        uint vertices,
        uint instances,
        uint first,
        uint firstInstance)
    {
        using var stageTiming = BeginTiming(stage: GraphicsStage.RecordVertexFetch);

        if (Volatile.Read(location: ref _vertexFetchExecutionReported) == 0
            && Interlocked.Exchange(
                location1: ref _vertexFetchExecutionReported,
                value: 1)
            == 0)
        {
            Console.Error.WriteLine(
                value: $"[graphics] IRX-GFX-DRAW-R13.1: guest execution enabled={ExecuteGuestVertexFetch}; "
                + "set IRX_EXECUTE_GUEST_DRAW=0 to disable this experimental path.");
        }

        if (!ExecuteGuestVertexFetch)
        {
            return RejectVertexFetchDraw(reason: "guest execution explicitly disabled by IRX_EXECUTE_GUEST_DRAW=0");
        }

        var state = StateFor(self: self);

        if (_host == null || Host(value: self) == 0 || *(uint*)(self + 0x10) != 0)
        {
            return RejectVertexFetchDraw(reason: "host direct command list unavailable");
        }

        // Admit complete triangle lists; the existing submission-time extent check
        // still enforces the fixed upload capacity for every referenced vertex.
        if (vertices == 0 || vertices > 1023 || vertices % 3 != 0 || instances != 1 || first != 0 || firstInstance != 0)
        {
            return RejectVertexFetchDraw(
                reason: $"unsupported draw arguments: vertices={vertices}, instances={instances}, "
                + $"first={first}, firstInstance={firstInstance}");
        }

        if (state.Topology != 4 || state.Viewports is not { Length: 1 } || state.Scissors is not { Length: 1 })
        {
            return RejectVertexFetchDraw(
                reason: $"unsupported raster state: topology={state.Topology}, "
                + $"viewports={state.Viewports?.Length ?? 0}, scissors={state.Scissors?.Length ?? 0}");
        }

        if (state.Targets.Length != 1)
        {
            return RejectVertexFetchDraw(reason: $"expected a single render target, found {state.Targets.Length}");
        }

        if (state.Graphics.Tables.Count != 0
            || state.Graphics.Constants.Count != 0
            || state.Graphics.Views.Count != 1
            || !state.Graphics.Views.TryGetValue(
                key: 0,
                value: out var source))
        {
            return RejectVertexFetchDraw(
                reason: $"unsupported root bindings: tables={state.Graphics.Tables.Count}, "
                + $"constants={state.Graphics.Constants.Count}, views={state.Graphics.Views.Count}; "
                + "expected only root SRV slot zero");
        }

        if (source.Kind != 1 || source.Address == 0 || (source.Address & 3UL) != 0)
        {
            return RejectVertexFetchDraw(
                reason: $"unsupported root SRV: kind={source.Kind}, address=0x{source.Address:X}");
        }

        if (state.MemoryBoundaries.Count > MaximumMemoryOperations - 2
            || state.HostViews.Count > MaximumCommandHostViews - 5
            || state.UploadBytes > UploadBudget - VertexFetchUploadCapacity)
        {
            return RejectVertexFetchDraw(
                reason: $"command-list budget exceeded: boundaries={state.MemoryBoundaries.Count}, "
                + $"hostReferences={state.HostViews.Count}, uploadBytes={state.UploadBytes}");
        }

        VertexFetchPipeline? translated;

        nint upload = 0;

        try
        {
            translated = GetVertexFetchPipeline(state: state);

            if (translated == null)
            {
                return RejectVertexFetchDraw(reason: "no supported translated native PSO");
            }

            if (translated.DepthBoundsEnabled
                && state.DepthBounds is { } bounds
                && !DepthTargetPolicy.IsEffectivelyDefaultBounds(
                    minimum: bounds.Min,
                    maximum: bounds.Max))
            {
                return RejectVertexFetchDraw(reason: "nondefault dynamic depth bounds are not yet replayed");
            }

            if (!TryReadShaderHeaderLength(
                    pair: translated.Pair,
                    length: out var _))
            {
                return RejectVertexFetchDraw(reason: "unsupported vertex header layout");
            }

            if (!TryResolveClear(
                    self: self,
                    handle: state.Targets[0],
                    kind: 20,
                    host: out var color,
                    cpuHandle: out var rtv,
                    viewFormat: out var colorFormat,
                    guestResource: out var guestTarget,
                    reportFailure: true))
            {
                return RejectVertexFetchDraw(reason: $"RTV resolution failed: handle=0x{state.Targets[0]:X}");
            }

            if (colorFormat != translated.ColorFormat)
            {
                return RejectVertexFetchDraw(
                    reason: $"RTV format {colorFormat} does not match PSO format {translated.ColorFormat}");
            }

            nint depth = 0;
            nint guestDepth = 0;
            nuint dsv = 0;

            if (state.Depth is { } depthHandle)
            {
                if (!TryResolveClear(
                        self: self,
                        handle: depthHandle,
                        kind: 21,
                        host: out depth,
                        cpuHandle: out dsv,
                        viewFormat: out var depthFormat,
                        guestResource: out guestDepth))
                {
                    return RejectVertexFetchDraw(reason: $"DSV resolution failed: handle=0x{depthHandle:X}");
                }

                if (depthFormat != 20 || color == depth)
                {
                    return RejectVertexFetchDraw(
                        reason: $"unsupported depth target: format={depthFormat}, aliasesColor={color == depth}");
                }
            }

            // The validated shader fetches from the root SRV using SV_VertexID.
            // Unused guest IA vertex and index views have no effect on this draw.

            // Capacity is fixed for this diagnostic slice; no guest payload is read during recording.
            var tracksRecyclableSlice = RectangleUploadPool is not null;
            nint drawUpload;
            ulong gpuAddress;

            if (tracksRecyclableSlice)
            {
                if (!TryReserveDrawUpload(
                        state: state,
                        bytes: VertexFetchUploadCapacity,
                        allowSharedPage: false,
                        slice: out var slice))
                {
                    return false;
                }

                drawUpload = slice.Host;
                gpuAddress = slice.GpuAddress;
            }
            else
            {
                var resultCode =
                    CreateHostResource(
                        description: HostBufferDescription(bytes: VertexFetchUploadCapacity),
                        heapKind: 2,
                        state: GenericRead,
                        output: &upload);

                if (resultCode < 0 || upload == 0)
                {
                    return RejectVertexFetchDraw(reason: $"host upload creation failed: 0x{resultCode:X8}");
                }

                drawUpload = upload;
                gpuAddress = ((ID3D12Resource*)upload)->GetGPUVirtualAddress();

                if (gpuAddress == 0 || (gpuAddress & 3UL) != 0)
                {
                    return RejectVertexFetchDraw(reason: "host upload GPU virtual address is invalid");
                }
            }

            var deferred = new VertexFetchVertexUpload(
                pair: translated.Pair,
                address: source.Address,
                first: first,
                count: vertices,
                host: drawUpload)
            {
                AlphaOnlyTarget = colorFormat == HostTextureViewFormats.A8Unorm,
                TracksRecyclableSlice = tracksRecyclableSlice,
                Target = guestTarget,
                DepthTarget = translated.WritesDepth
                    ? guestDepth
                    : 0
            };

            if (!tracksRecyclableSlice)
            {
                state.HostViews.Add(item: upload);
                upload = 0;
                state.UploadBytes += VertexFetchUploadCapacity;
            }

            // No recoverable fallback after a segment has been sealed: doing so would leave a
            // partly recorded draw in the list. The existing segment helper fail-fasts on failure.
            SealMemoryBoundary(
                self: self,
                state: state,
                write: null,
                wait: null,
                draw: new VertexFetchDrawBoundary(
                    Upload: deferred,
                    Complete: false));

            var list = Host(value: self);
            var commands = (ID3D12GraphicsCommandList*)list;
            var colorView = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = rtv };
            var depthView = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = dsv };

            TransitionHostResource(
                list: list,
                resource: color,
                before: 0,
                after: 4);

            if (depth != 0)
            {
                TransitionHostResource(
                    list: list,
                    resource: depth,
                    before: 0,
                    after: 0x10);
            }

            commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)translated.Pipeline);

            commands->SetGraphicsRootSignature(pRootSignature: (ID3D12RootSignature*)translated.Root);

            commands->SetGraphicsRootShaderResourceView(
                RootParameterIndex: 0,
                BufferLocation: gpuAddress);

            // SealMemoryBoundary already replayed topology, viewports, scissors, blend and stencil.
            commands->OMSetRenderTargets(
                NumRenderTargetDescriptors: 1,
                pRenderTargetDescriptors: &colorView,
                RTsSingleHandleToDescriptorRange: false,
                pDepthStencilDescriptor: depth == 0
                    ? null
                    : &depthView);

            RecordHostGpuCommand(
                self: self,
                operation: "R13 DrawInstanced");

            commands->DrawInstanced(
                VertexCountPerInstance: vertices,
                InstanceCount: instances,
                StartVertexLocation: first,
                StartInstanceLocation: firstInstance);

            commands->OMSetRenderTargets(
                NumRenderTargetDescriptors: 0,
                pRenderTargetDescriptors: null,
                RTsSingleHandleToDescriptorRange: false,
                pDepthStencilDescriptor: null);

            if (depth != 0)
            {
                TransitionHostResource(
                    list: list,
                    resource: depth,
                    before: 0x10,
                    after: 0);
            }

            TransitionHostResource(
                list: list,
                resource: color,
                before: 4,
                after: 0);

            // A second boundary proves that the submitted draw has completed before we report success.
            // This is deliberately synchronous validation, not the production queue scheduling design.
            SealMemoryBoundary(
                self: self,
                state: state,
                write: null,
                wait: null,
                draw: new VertexFetchDrawBoundary(
                    Upload: deferred,
                    Complete: true));

            TraceGraphicsSuccess(
                message: $"[graphics] IRX-GFX-DRAW-R13: RECORDED guest draw; "
                + $"source=0x{source.Address:X}, vertices={vertices}, colorFormat={colorFormat}, "
                + $"depthBound={depth != 0}, boundaries={state.MemoryBoundaries.Count}; awaiting submission.");

            return true;
        }
        finally
        {
            if (upload != 0)
            {
                _ = HostRelease(value: upload);
            }
        }
    }

    private static bool RejectVertexFetchDraw(
        string reason)
    {
        if (ShouldReportGraphicsRefusal(
                counter: ref _vertexFetchContractRefusals,
                count: out var count))
        {
            Console.Error.WriteLine(value: $"[graphics] IRX-GFX-DRAW-R13: REFUSED: {reason}; observations={count}.");
        }

        return false;
    }

    private static VertexFetchPipeline? GetVertexFetchPipeline(
        RecordedCommandState state)
    {
        if (!IsRootSignature(value: state.Graphics.Signature) || state.Pipeline == 0)
        {
            return null;
        }

        var cache = VertexFetchPipelines.GetOrCreateValue(key: state);
        var depthBound = state.Depth.HasValue;

        if (cache.TryGetValue(
                key: state.Pipeline,
                value: out var cached))
        {
            // Even on cache hits, require the current guest root to match the retained pipeline.
            lock (PipelineGate)
            {
                return cached.DepthBound == depthBound
                    && GraphicsPipelines.TryGetValue(
                        key: state.Pipeline,
                        value: out var metadata)
                    && metadata.Root == state.Graphics.Signature
                        ? cached
                        : null;
            }
        }

        GraphicsPipelineMetadata? pipeline;

        lock (PipelineGate)
        {
            _ = GraphicsPipelines.TryGetValue(
                key: state.Pipeline,
                value: out pipeline);
        }

        if (pipeline == null
            || pipeline.Root != state.Graphics.Signature
            || pipeline.Shaders.Count != 2
            || !TryPrepareVertexFetchHostState(
                guest: pipeline,
                depthBound: depthBound,
                host: out var hostState,
                colorFormat: out var colorFormat))
        {
            return null;
        }

        var vertex = pipeline.Shaders.FirstOrDefault(predicate: static shader => shader.Stage == 1);
        var pixel = pipeline.Shaders.FirstOrDefault(predicate: static shader => shader.Stage == 2);
        var depth = hostState.State.FirstOrDefault(predicate: static record => record.Kind == 21);

        if (vertex == null || pixel == null || depth == null || depth.Bytes.Length != 64)
        {
            return null;
        }

        // The candidate builder rejects duplicate/unsupported stream records. Nondefault
        // dynamic bounds are refused at each draw, including when the PSO is cached.
        var depthBoundsEnabled = BinaryPrimitives.ReadUInt32LittleEndian(source: depth.Bytes.AsSpan(start: 56)) != 0;

        if (SharedVertexFetchPipelines.Acquire(
                metadata: pipeline,
                state: state) is { } shared)
        {
            cache.Add(
                key: state.Pipeline,
                value: shared);

            return shared;
        }

        var root = (void*)null;

        nint nativePipeline = 0;

        try
        {
            var pair = Rdna2VertexFetchCompiler.Translate(
                vertex: vertex.Container.Bytes,
                pixel: pixel.Container.Bytes,
                root: RootSignatureBlob(value: pipeline.Root)
                    .ToArray());

            var report = Console.Error;

            var vertexShader = CompileHostShader(
                source: pair.VertexSource,
                profile: "vs_5_1",
                report: report);

            var pixelShader = CompileHostShader(
                source: pair.PixelSource,
                profile: "ps_5_1",
                report: report);

            var rootBlob = SerializeHostRoot(
                pair: pair,
                report: report);

            if (vertexShader == null || pixelShader == null || rootBlob == null)
            {
                return null;
            }

            var iid = RootSignatureId;

            fixed (byte* bytes = rootBlob)
            {
                var resultCode = CreateWorkbenchRootSignature(
                    nodes: 0,
                    data: bytes,
                    size: (nuint)rootBlob.Length,
                    iid: &iid,
                    root: &root);

                if (resultCode < 0 || root == null)
                {
                    _ = RejectVertexFetchDraw(reason: $"native root creation failed: 0x{resultCode:X8}");

                    return null;
                }
            }

            nativePipeline = CreatePipelineCandidate(
                root: root,
                vertexShader: vertexShader,
                pixelShader: pixelShader,
                pipeline: hostState,
                report: report,
                allowDepthless: !depthBound,
                colorFormat: colorFormat);

            if (nativePipeline == 0)
            {
                return null;
            }

            var result = new VertexFetchPipeline(
                Pair: pair,
                Root: (nint)root,
                Pipeline: nativePipeline,
                ColorFormat: colorFormat,
                DepthBound: depthBound,
                WritesDepth: DepthTargetPolicy.WritesDepth(pipeline: hostState),
                DepthBoundsEnabled: depthBoundsEnabled);

            state.HostViews.Add(item: (nint)root);

            root = null;

            state.HostViews.Add(item: nativePipeline);

            nativePipeline = 0;

            cache.Add(
                key: state.Pipeline,
                value: result);

            SharedVertexFetchPipelines.Publish(
                metadata: pipeline,
                value: result);

            report.WriteLine(
                value: "[graphics] IRX-GFX-DRAW-R13: retained translated root and PSO for command-list lifetime.");

            return result;
        }
        catch (Exception exception) when (exception is InvalidDataException
                                              or ArgumentException
                                              or NotSupportedException
                                              or OverflowException
                                              or DllNotFoundException
                                              or EntryPointNotFoundException)
        {
            _ = RejectVertexFetchDraw(reason: $"pipeline translation: {exception.Message}");

            return null;
        }
        finally
        {
            if (nativePipeline != 0)
            {
                _ = HostRelease(value: nativePipeline);
            }

            if (root != null)
            {
                _ = HostRelease(value: (nint)root);
            }
        }
    }

    private static void VerifyVertexFetchBoundaryRecording(
        nint list,
        RecordedCommandState state)
    {
        var pair = new VertexFetchShaderPair(
            VertexSource: string.Empty,
            PixelSource: string.Empty,
            Register: 0,
            Space: 3,
            Position: new VertexFetchField(
                HeaderOffset: 0,
                Components: 3),
            Attribute: new VertexFetchField(
                HeaderOffset: 12,
                Components: 4));

        var upload = new VertexFetchVertexUpload(
            pair: pair,
            address: 0x10000,
            first: 0,
            count: 3,
            host: 0);

        var before = state.MemoryBoundaries.Count;

        SealMemoryBoundary(
            self: list,
            state: state,
            write: null,
            wait: null,
            draw: new VertexFetchDrawBoundary(
                Upload: upload,
                Complete: false));

        SealMemoryBoundary(
            self: list,
            state: state,
            write: null,
            wait: null,
            draw: new VertexFetchDrawBoundary(
                Upload: upload,
                Complete: true));

        var prepareWithWait = new MemoryBoundary(
            Host: 0,
            Write: null,
            Wait: new MemoryWait(
                Address: 0x10000,
                Comparison: 3,
                Reference: 0,
                Bytes: 4),
            Copy: null,
            Draw: new VertexFetchDrawBoundary(
                Upload: upload,
                Complete: false),
            Rectangle: null,
            Textured: null,
            Compute: null);

        if (state.MemoryBoundaries.Count != before + 2
            || upload.Phase != 0
            || prepareWithWait.IsDrawPreparation
            || state.MemoryBoundaries[index: before].Draw is not { Complete: false } prepare
            || state.MemoryBoundaries[index: before + 1].Draw is not { Complete: true } complete
            || !state.MemoryBoundaries[index: before].IsDrawPreparation
            || state.MemoryBoundaries[index: before + 1].IsDrawPreparation
            || !ReferenceEquals(
                objA: prepare.Upload,
                objB: upload)
            || !ReferenceEquals(
                objA: complete.Upload,
                objB: upload))
        {
            throw new InvalidOperationException(message: "R13 deferred draw boundary recording failed.");
        }

        var recyclableUpload =
            new VertexFetchVertexUpload(
                pair: pair,
                address: upload.Address,
                first: upload.First,
                count: upload.Count,
                host: upload.Host)
            {
                TracksRecyclableSlice = true
            };

        var retirement = new VertexFetchDrawBoundary(
            Upload: recyclableUpload,
            Complete: true);

        if (WasCompletedVertexFetchSlice(draw: retirement))
        {
            throw new InvalidOperationException(message: "Unsubmitted vertex-fetch draw allowed upload reuse.");
        }

        recyclableUpload.Phase = VertexFetchUploadPreparedPhase;

        if (WasCompletedVertexFetchSlice(draw: retirement))
        {
            throw new InvalidOperationException(message: "In-flight vertex-fetch draw allowed upload reuse.");
        }

        recyclableUpload.Phase = VertexFetchUploadCompletedPhase;

        if (!WasCompletedVertexFetchSlice(draw: retirement)
            || WasCompletedVertexFetchSlice(draw: retirement with { Complete = false }))
        {
            throw new InvalidOperationException(message: "Vertex-fetch upload retirement check failed.");
        }

        var prepareBoundary = state.MemoryBoundaries[index: before];
        var completeBoundary = state.MemoryBoundaries[index: before + 1];

        if (!IsMatchingDeferredDrawPair(
                preparation: prepareBoundary,
                completion: completeBoundary)
            || IsMatchingDeferredDrawPair(
                preparation: prepareWithWait,
                completion: completeBoundary)
            || IsMatchingDeferredDrawPair(
                preparation: completeBoundary,
                completion: prepareBoundary)
            || IsSkippedDeferredDrawCompletion(boundary: completeBoundary))
        {
            throw new InvalidOperationException(message: "Deferred draw isolation contract failed.");
        }

        upload.Phase = VertexFetchUploadPreparedPhase;

        if (!TryMarkDeferredDrawSkipped(boundary: prepareBoundary)
            || !IsSkippedDeferredDrawCompletion(boundary: completeBoundary)
            || TryMarkDeferredDrawSkipped(boundary: prepareBoundary)
            || WasCompletedVertexFetchSlice(
                draw: new VertexFetchDrawBoundary(
                    Upload: upload,
                    Complete: true))
            || !CompleteSkippedDeferredDraw(phase: ref upload.Phase)
            || IsSkippedDeferredDrawCompletion(boundary: completeBoundary)
            || CompleteSkippedDeferredDraw(phase: ref upload.Phase))
        {
            throw new InvalidOperationException(message: "Deferred draw skip lifecycle contract failed.");
        }

        upload.Phase = 0;

        Console.WriteLine(
            value:
            "[graphics-probe] Deferred draw isolation, preparation/completion and skip lifecycle passed (CPU only).");
    }

    private static void ExecuteVertexFetchDrawBoundary(
        nint queue,
        VertexFetchDrawBoundary boundary)
    {
        using var stageTiming = BeginTiming(stage: GraphicsStage.ExecuteVertexFetch);

        var upload = boundary.Upload;

        if (boundary.Complete)
        {
            if (CompleteSkippedDeferredDraw(phase: ref upload.Phase))
            {
                return;
            }

            if (Interlocked.CompareExchange(
                    location1: ref upload.Phase,
                    value: VertexFetchUploadCompletedPhase,
                    comparand: VertexFetchUploadPreparedPhase)
                != VertexFetchUploadPreparedPhase)
            {
                Environment.FailFast(message: "[graphics] R13 draw completion arrived before source preparation.");
            }

            MarkGpuWrite(
                resource: upload.Target,
                queue: queue);

            if (upload.DepthTarget != 0)
            {
                MarkGpuWrite(
                    resource: upload.DepthTarget,
                    queue: queue);
            }

            Interlocked.Increment(location: ref _draws);

            if (upload.AlphaOnlyTarget)
            {
                TraceGraphicsSuccess(message: "[graphics] Depthless A8 guest triangle GPU completed.");
            }
            else
            {
                TraceGraphicsSuccess(
                    message: "[graphics] IRX-GFX-DRAW-R13: GPU COMPLETED guest draw "
                    + "(CPU-authoritative source assumption; presentation not verified).");
            }

            TraceColor(
                queue: queue,
                target: upload.Target,
                stage: "R13-output");

            return;
        }

        // Each recorded diagnostic draw is single-use. A normal reset creates a new allocation.
        // Reject resubmission instead of mutating storage that another execution could reference.
        if (Interlocked.CompareExchange(
                location1: ref upload.Phase,
                value: VertexFetchUploadPreparedPhase,
                comparand: 0)
            != 0)
        {
            Environment.FailFast(message: "[graphics] R13 experimental draw cannot be resubmitted without list reset.");
        }

        if (!TryReadShaderHeaderLength(
                pair: upload.Pair,
                length: out var headerLength))
        {
            RefuseDeferredDraw(reason: "R13 invalid vertex-fetch header layout.");
        }

        Span<byte> header = stackalloc byte[headerLength];

        ulong extent = 0;

        if (!TryReadGuestMemory(
                address: upload.Address,
                destination: header)
            || !Rdna2VertexFetchCompiler.TryGetReadExtent(
                pair: upload.Pair,
                header: header,
                firstVertex: upload.First,
                vertexCount: upload.Count,
                maximumBytes: VertexFetchUploadCapacity,
                bytes: out extent)
            || extent < (ulong)headerLength)
        {
            RefuseDeferredDraw(reason: "R13 submission-time vertex-fetch header or extent refused.");
        }

        var bytes = checked((int)extent);

        byte[]? rented = null;

        var snapshot = bytes <= 256
            ? stackalloc byte[bytes]
            : (rented = ArrayPool<byte>.Shared.Rent(minimumLength: bytes)).AsSpan(
                start: 0,
                length: bytes);

        try
        {
            if (!TryReadGuestMemory(
                    address: upload.Address,
                    destination: snapshot)
                || !snapshot[..headerLength]
                    .SequenceEqual(other: header))
            {
                RefuseDeferredDraw(reason: "R13 submission-time source unreadable or header changed.");
            }

            // Copy the validated CPU snapshot once into write-combined memory; never read back from the UPLOAD heap.
            var noRead = default(HostRange);

            void* mapped = null;

            var resultCode = ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(
                value: upload.Host,
                index: 8))(
                upload.Host,
                0,
                &noRead,
                &mapped);

            if (resultCode < 0 || mapped == null)
            {
                Environment.FailFast(message: $"[graphics] R13 upload map failed: 0x{resultCode:X8}.");
            }

            var written = default(HostRange);

            try
            {
                snapshot.CopyTo(
                    destination: new Span<byte>(
                        pointer: mapped,
                        length: bytes));

                written.End = (nuint)bytes;
            }
            finally
            {
                ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)Slot(
                    value: upload.Host,
                    index: 9))(
                    upload.Host,
                    0,
                    &written);
            }
        }
        finally
        {
            if (rented != null)
            {
                ArrayPool<byte>.Shared.Return(
                    array: rented,
                    clearArray: true);
            }
        }

        TraceGraphicsSuccess(
            message: $"[graphics] IRX-GFX-DRAW-R13: UPLOADED {bytes} guest bytes after preceding GPU boundaries.");
    }
}
