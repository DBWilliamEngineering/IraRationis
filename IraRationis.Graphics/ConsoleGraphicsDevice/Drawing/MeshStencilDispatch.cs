// /*
//  * @file MeshStencilDispatch.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\MeshStencilDispatch.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file MeshStencilDispatch.cs
 * @description Experimental native mesh execution for the captured stencil-position contract.
 * @author Damon William
 * @date 2026-11-29
 * @details Diagnostic only: does not translate material pixel effects or establish allocation coherence.
 */

using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Mesh;
using IraRationis.Shaders.Native;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int MeshInputLimit = 1024 * 1024;

    private const int MeshPsoCapacity = 1024;

    private static readonly Guid MeshList6Id = new(g: "c3827890-e548-4cfa-96cf-5689a9370f80");

    private static readonly bool EnableMeshStencilProbe =
        Environment.GetEnvironmentVariable(variable: "IRX_PROBE_MESH_STENCIL") == "1";
    private static readonly bool EnableMeshColorProbe =
        Environment.GetEnvironmentVariable(variable: "IRX_PROBE_MESH_COLOR") == "1";
    private static readonly Lazy<(nint Root, nint Pipeline)>[] MeshStencilPipelines =
        CreateMeshStencilPipelines();
    private static readonly Lazy<(nint Root, nint Pipeline)> MeshColorProbePipeline =
        new(
            valueFactory: () => CreateMeshStencilPipeline(
                colorPass: true,
                writeMask: 0));

    private static MeshNativeBindingPlan? _meshNativeBindings;

    private static Lazy<(nint Root, nint Pipeline)>[] CreateMeshStencilPipelines()
    {
        // One immutable PSO per stencil bit, created only on first use. The
        // dynamic stencil reference is deliberately not part of the cache key.
        var pipelines = new Lazy<(nint Root, nint Pipeline)>[MeshStencilStateContract.BitCount];

        for (var bit = 0; bit < pipelines.Length; bit++)
        {
            var writeMask = (byte)(1U << bit);

            pipelines[bit] = new Lazy<(nint Root, nint Pipeline)>(
                valueFactory: () => CreateMeshStencilPipeline(
                    colorPass: false,
                    writeMask: writeMask));
        }

        return pipelines;
    }

    private static (nint Root, nint Pipeline) GetMeshStencilPipeline(
        byte writeMask)
    {
        if (!MeshStencilStateContract.TryGetPipelineIndex(
                writeMask: writeMask,
                index: out var index))
        {
            return default((nint Root, nint Pipeline));
        }

        return MeshStencilPipelines[index].Value;
    }

    private static MeshNativeBindingPlan? GetMeshNativeBindings(
        GraphicsPipelineMetadata metadata)
    {
        var existing = Volatile.Read(location: ref _meshNativeBindings);

        if (existing != null)
        {
            return existing;
        }

        // Caller has already verified both full shader container hashes.
        var stage = metadata.Shaders.Single(predicate: static shader => shader.Stage == 24);

        try
        {
            var programs = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: stage.Container.Bytes));

            if (programs.Count != 1
                || !MeshNativeBindingPlan.TryCreate(
                    resources: NativeBindingMetadata.ReadArchiveResources(table: programs[index: 0].UsedResources),
                    plan: out var plan)
                || plan == null)
            {
                return null;
            }

            _ = Interlocked.CompareExchange(
                location1: ref _meshNativeBindings,
                value: plan,
                comparand: null);

            Console.Error.WriteLine(
                value: $"[graphics] IRX-MESH binding metadata: table={plan.TableSlot}; material={plan.MaterialOffset}; "
                + $"geometry={plan.GeometryOffset}; texture={plan.TextureOffset}; constants={plan.ConstantOffset}; rootSRV={plan.RootSrvSlot}.");

            return Volatile.Read(location: ref _meshNativeBindings);
        }
        catch (InvalidDataException exception)
        {
            RejectMeshStencil(reason: exception.Message);

            return null;
        }
    }

    private static bool TryRecordMeshStencil(
        nint self,
        uint x,
        uint y,
        uint z)
    {
        var state = StateFor(self: self);
        GraphicsPipelineMetadata? metadata;

        lock (PipelineGate)
        {
            _ = GraphicsPipelines.TryGetValue(
                key: state.Pipeline,
                value: out metadata);
        }

        if (metadata == null
            || metadata.Root != state.Graphics.Signature
            || !metadata.CompleteStream
            || metadata.Shaders.Count != 2
            || !metadata.Shaders.Any(predicate: static s => s.Stage == 24 && s.Hash == CapturedMeshHash)
            || !metadata.Shaders.Any(predicate: static s => s.Stage == 2 && s.Hash == CapturedMeshPixelHash))
        {
            return false;
        }

        if (!EnableMeshStencilProbe)
        {
            return RejectMeshStencil(
                reason: "set IRX_PROBE_MESH_STENCIL=1 to enable the diagnostic stencil-only renderer");
        }

        var colorPass = state.Targets.Length == 5 && !state.Depth.HasValue;
        var stencil = state.Stencil ?? 0;
        byte stencilWriteMask = 0;

        if (_host == null
            || Host(value: self) == 0
            || *(uint*)(self + 0x10) != 0
            || x is 0 or > 65535
            || y != 1
            || z != 1
            || state.Viewports is not [var viewport]
            || state.Scissors is not [var scissor])
        {
            return RejectMeshStencil(reason: "unsupported host, command list, groups, viewport or scissor");
        }

        if (state.MemoryBoundaries.Count >= MaximumMemoryOperations - 1
            || state.HostViews.Count
            > MaximumCommandHostViews
            - (colorPass
                ? 7
                : 4))
        {
            return RejectMeshStencil(
                reason:
                $"command budget: boundaries={state.MemoryBoundaries.Count}; hostViews={state.HostViews.Count}");
        }

        if (colorPass)
        {
            if (!EnableMeshColorProbe)
            {
                return RejectMeshStencil(reason: "IRX_PROBE_MESH_COLOR=1 is required for the color diagnostic");
            }

            if (!IsMeshColorProbeState(metadata: metadata))
            {
                return RejectMeshStencil(reason: "color diagnostic fixed state differs (see PSO identity evidence)");
            }
        }
        else if (state.Targets.Length != 0
                 || !state.Depth.HasValue
                 || !state.Stencil.HasValue
                 || stencil > byte.MaxValue
                 || !IsMeshStencilState(
                     metadata: metadata,
                     writeMask: out stencilWriteMask))
        {
            return RejectMeshStencil(reason: "stencil diagnostic attachments, reference or fixed state differ");
        }

        var nativeBindings = GetMeshNativeBindings(metadata: metadata);

        if (nativeBindings == null
            || !state.Graphics.Tables.TryGetValue(
                key: nativeBindings.TableSlot,
                value: out var table)
            || !state.Graphics.Views.TryGetValue(
                key: nativeBindings.RootSrvSlot,
                value: out var rootView)
            || rootView.Kind != 1)
        {
            return RejectMeshStencil(reason: "recording-time native table or root SRV binding");
        }

        if (!TryPlanMeshStencilUpload(
                table: table,
                nativeBindings: nativeBindings,
                root: rootView.Address,
                groups: (int)x,
                layout: out var layout))
        {
            return RejectMeshStencil(
                reason: $"recording-time mesh upload range: groups={x}; table=0x{table:X}; "
                + $"root=0x{rootView.Address:X}; stencilMask=0x{stencilWriteMask:X2}");
        }

        nint targetHost;
        nint targetResource;
        nuint targetView = 0;
        Span<ColorPassAttachment> colorAttachments = stackalloc ColorPassAttachment[5];

        if (colorPass)
        {
            ReadOnlySpan<DXGI_FORMAT> formats =
            [
                (DXGI_FORMAT)29, (DXGI_FORMAT)28, (DXGI_FORMAT)28,
                (DXGI_FORMAT)28, (DXGI_FORMAT)28
            ];

            if (viewport.TopLeftX != 0
                || viewport.TopLeftY != 0
                || viewport.MinDepth != 0
                || viewport.MaxDepth != 1
                || !float.IsFinite(f: viewport.Width)
                || !float.IsFinite(f: viewport.Height)
                || viewport.Width is < 1 or > 16384
                || viewport.Height is < 1 or > 16384
                || viewport.Width != MathF.Truncate(x: viewport.Width)
                || viewport.Height != MathF.Truncate(x: viewport.Height)
                || scissor.left != 0
                || scissor.top != 0
                || scissor.right != (int)viewport.Width
                || scissor.bottom != (int)viewport.Height
                || !TryResolveColorPassAttachments(
                    list: self,
                    handles: state.Targets,
                    formats: formats,
                    width: (uint)viewport.Width,
                    height: (uint)viewport.Height,
                    excludedSource: 0,
                    excludedDepth: 0,
                    attachments: colorAttachments,
                    allowMipViews: true))
            {
                return RejectMeshStencil(
                    reason: "decoration color target format, alias or selected mip extent differs");
            }

            targetHost = colorAttachments[index: 0].Host;
            targetResource = colorAttachments[index: 0].Resource;
        }
        else if (state.Depth is not { } depth
                 || !TryResolveClear(
                     self: self,
                     handle: depth,
                     kind: 21,
                     host: out targetHost,
                     cpuHandle: out targetView,
                     viewFormat: out var targetFormat,
                     guestResource: out targetResource,
                     reportFailure: true)
                 || targetFormat != 20
                 || !IsFullEntityMaskDraw(
                     attachment: ((ResourceObject*)targetResource)->Description,
                     viewport: viewport,
                     scissor: scissor))
        {
            return RejectMeshStencil(reason: "depth-stencil attachment or viewport");
        }

        var generation = ((ResourceObject*)targetResource)->Generation;

        var pipeline = colorPass
            ? MeshColorProbePipeline.Value
            : GetMeshStencilPipeline(writeMask: stencilWriteMask);

        if (pipeline.Root == 0 || pipeline.Pipeline == 0)
        {
            return RejectMeshStencil(reason: "host mesh PSO unavailable");
        }

        var capacity = layout.Capacity;

        if ((ulong)capacity > UploadBudget || state.UploadBytes > UploadBudget - (ulong)capacity)
        {
            return RejectMeshStencil(reason: "command upload budget");
        }

        nint upload = 0, heap = 0;
        void* list6 = null;

        try
        {
            if (!CreateIndexedUiHeap(
                    kind: 0,
                    count: 2,
                    heap: out heap)
                || CreateHostResource(
                    description: HostBufferDescription(bytes: (ulong)capacity),
                    heapKind: 2,
                    state: GenericRead,
                    output: &upload)
                < 0
                || upload == 0)
            {
                return RejectMeshStencil(reason: "upload allocation or descriptor heap");
            }

            var resource = (ID3D12Resource*)upload;
            var nativeHeap = (ID3D12DescriptorHeap*)heap;
            var cpu = nativeHeap->GetCPUDescriptorHandleForHeapStart();
            var gpu = nativeHeap->GetGPUDescriptorHandleForHeapStart();
            var address = resource->GetGPUVirtualAddress();
            var increment = _host->GetDescriptorHandleIncrementSize(DescriptorHeapType: 0);

            if (cpu.ptr == 0 || gpu.ptr == 0 || address == 0 || (address & 255) != 0 || increment == 0)
            {
                return RejectMeshStencil(reason: "invalid host descriptor or GPU address");
            }

            WriteMeshRawSrv(
                resource: resource,
                cpu: cpu,
                offset: MeshStencilUploadLayout.ConstantsAllocation,
                bytes: layout.GeometryBytes);

            cpu.ptr += increment;

            WriteMeshRawSrv(
                resource: resource,
                cpu: cpu,
                offset: layout.UvOffset,
                bytes: layout.UvBytes);

            // The command list owns both allocations until its normal reset/fence lifecycle.
            var ownedUpload = upload;
            state.HostViews.Add(item: upload);
            state.HostViews.Add(item: heap);
            state.UploadBytes += (ulong)capacity;
            upload = heap = 0;

            // Re-read and validate after the preceding segment has completed. Refuse changed lengths;
            // descriptors were sized at recording, and no snapshot is reused across submissions.
            var preparation = new MeshStencilPreparation(
                TargetResource: targetResource,
                TargetGeneration: generation,
                TargetHost: targetHost,
                Upload: ownedUpload,
                Table: table,
                RootAddress: rootView.Address,
                Groups: x,
                Layout: layout,
                NativeBindings: nativeBindings,
                ColorTargets: colorPass
                    ? colorAttachments.ToArray()
                    : null);

            SealMemoryBoundary(
                self: self,
                state: state,
                write: null,
                wait: null,
                meshPreparation: preparation);

            var list = Host(value: self);
            var commands = (ID3D12GraphicsCommandList*)list;
            var iid = MeshList6Id;

            var hr = (int)commands->QueryInterface(
                riid: &iid,
                ppvObject: &list6);

            if (hr < 0 || list6 == null)
            {
                Environment.FailFast(message: $"[graphics] Mesh stencil list6 query failed: 0x{hr:X8}.");
            }

            var dsv = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = targetView };

            commands->SetDescriptorHeaps(
                NumDescriptorHeaps: 1,
                ppDescriptorHeaps: &nativeHeap);

            commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)pipeline.Pipeline);
            commands->SetGraphicsRootSignature(pRootSignature: (ID3D12RootSignature*)pipeline.Root);

            commands->SetGraphicsRootDescriptorTable(
                RootParameterIndex: 0,
                BaseDescriptor: gpu);

            commands->SetGraphicsRootConstantBufferView(
                RootParameterIndex: 1,
                BufferLocation: address);

            commands->RSSetViewports(
                NumViewports: 1,
                pViewports: &viewport);

            commands->RSSetScissorRects(
                NumRects: 1,
                pRects: &scissor);

            if (colorPass)
            {
                BindColorPassAttachments(
                    list: list,
                    attachments: colorAttachments,
                    depth: null);
            }
            else
            {
                TransitionHostResource(
                    list: list,
                    resource: targetHost,
                    before: 0,
                    after: 0x10);

                commands->OMSetStencilRef(StencilRef: stencil);

                commands->OMSetRenderTargets(
                    NumRenderTargetDescriptors: 0,
                    pRenderTargetDescriptors: null,
                    RTsSingleHandleToDescriptorRange: false,
                    pDepthStencilDescriptor: &dsv);
            }

            RecordHostGpuCommand(
                self: self,
                operation: colorPass
                    ? "Mesh color diagnostic DispatchMesh"
                    : "Mesh stencil diagnostic DispatchMesh");

            ((ID3D12GraphicsCommandList6*)list6)->DispatchMesh(
                ThreadGroupCountX: x,
                ThreadGroupCountY: y,
                ThreadGroupCountZ: z);

            if (colorPass)
            {
                // Diagnostic producer is tracked separately at its completion fence.
                FinishColorPassAttachments(
                    list: list,
                    state: state,
                    attachments: colorAttachments,
                    writableSlots: 0);

                Console.Error.WriteLine(
                    value: $"[graphics] IRX-MESH-R7 color diagnostic recorded: groups={x}; "
                    + $"extent={viewport.Width}x{viewport.Height}; mip={colorAttachments[index: 0].Subresource}; material sampling omitted.");
            }
            else
            {
                commands->OMSetRenderTargets(
                    NumRenderTargetDescriptors: 0,
                    pRenderTargetDescriptors: null,
                    RTsSingleHandleToDescriptorRange: false,
                    pDepthStencilDescriptor: null);

                TransitionHostResource(
                    list: list,
                    resource: targetHost,
                    before: 0x10,
                    after: 0);
            }

            // Do not publish a resource-wide writer for incomplete diagnostic translations.
            SealMemoryBoundary(
                self: self,
                state: state,
                write: null,
                wait: null,
                meshComplete: true);

            if (!colorPass)
            {
                Console.Error.WriteLine(
                    value: $"[graphics] Mesh stencil DispatchMesh recorded (groups={x}, stencil-only diagnostic); "
                    + $"writeMask=0x{stencilWriteMask:X2}; reference=0x{stencil:X2}.");
            }

            return true;
        }
        finally
        {
            ReleaseHostObject(value: (nint)list6);
            ReleaseHostObject(value: upload);
            ReleaseHostObject(value: heap);
        }
    }

    private static void PrepareMeshStencil(
        nint queue,
        MeshStencilPreparation preparation)
    {
        if (!IsResource(value: preparation.TargetResource)
            || ((ResourceObject*)preparation.TargetResource)->Generation != preparation.TargetGeneration
            || ((ResourceObject*)preparation.TargetResource)->HostResource != preparation.TargetHost)
        {
            Environment.FailFast(message: "[graphics] Mesh stencil target generation or host backing changed.");
        }

        var writer = GetResourceWriterQueue(resource: preparation.TargetResource);

        // Selected color subresources are checked below; do not assume mip zero.
        if ((writer != 0 && writer != queue)
            || HasConflictingDiagnosticWriter(
                resource: preparation.TargetResource,
                subresource: preparation.ColorTargets is { Length: > 0 } targetsForWriter
                    ? targetsForWriter[0].Subresource
                    : 1U,
                queue: queue))
        {
            Environment.FailFast(message: "[graphics] Mesh target has an unresolved cross-queue writer.");
        }

        if (preparation.ColorTargets is { } targets)
        {
            foreach (var target in targets)
            {
                if (!IsResource(value: target.Resource)
                    || ((ResourceObject*)target.Resource)->Generation != target.ResourceGeneration
                    || ((ResourceObject*)target.Resource)->HostResource != target.Host)
                {
                    Environment.FailFast(message: "[graphics] Mesh color attachment backing changed.");
                }

                var resourceWriter = GetResourceWriterQueue(resource: target.Resource);

                var subresourceWriter = GetColorSubresourceWriter(
                    value: target.Resource,
                    subresource: target.Subresource);

                if ((resourceWriter != 0 && resourceWriter != queue)
                    || (subresourceWriter != 0 && subresourceWriter != queue))
                {
                    Environment.FailFast(
                        message: "[graphics] Mesh color attachment has an unresolved cross-queue writer.");
                }
            }
        }

        if (!TryReadMeshStencilBindings(
                table: preparation.Table,
                nativeBindings: preparation.NativeBindings,
                bindings: out var bindings))
        {
            throw new MeshInputUnavailable(
                reason: "Mesh submission refused: material, geometry or constant descriptor unavailable.");
        }

        if (!preparation.Layout.CanFitGeometry(bytes: bindings.Geometry.Length))
        {
            throw new MeshInputUnavailable(
                reason: $"Mesh submission refused: geometry length={bindings.Geometry.Length}; "
                + $"retained capacity={preparation.Layout.GeometryBytes}; groups={preparation.Groups}.");
        }

        var layout = preparation.Layout;
        var rented = ArrayPool<byte>.Shared.Rent(minimumLength: layout.Capacity + bindings.Materials.Length);

        try
        {
            var snapshot = rented.AsSpan(
                start: 0,
                length: layout.Capacity);

            var materials = rented.AsSpan(
                start: layout.Capacity,
                length: bindings.Materials.Length);

            if (!TryFillMeshStencilUpload(
                    preparation: preparation,
                    bindings: bindings,
                    snapshot: snapshot,
                    materials: materials,
                    reason: out var reason))
            {
                throw new MeshInputUnavailable(
                    reason: $"Mesh submission refused: {reason}; "
                    + $"color={preparation.ColorTargets != null}; groups={preparation.Groups}; "
                    + $"table=0x{preparation.Table:X}; root=0x{preparation.RootAddress:X}; "
                    + $"geometryBytes={bindings.Geometry.Length}; materialBytes={bindings.Materials.Length}; "
                    + $"recordedGeometry={layout.GeometryLength}; recordedUv={layout.UvLength}; "
                    + $"geometryCapacity={layout.GeometryBytes}; uvCapacity={layout.UvBytes}.");
            }

            MapPlanarColorUpload(
                host: preparation.Upload,
                snapshot: snapshot);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(array: rented);
        }

        TraceGraphicsSuccess(
            message:
            $"[graphics] Mesh stencil upload prepared (groups={preparation.Groups}, bytes={layout.Capacity}).");
    }

    private static bool TryPlanMeshStencilUpload(
        ulong table,
        MeshNativeBindingPlan nativeBindings,
        ulong root,
        int groups,
        out MeshStencilUploadLayout layout)
    {
        layout = default(MeshStencilUploadLayout);

        if (!TryReadMeshStencilBindings(
                table: table,
                nativeBindings: nativeBindings,
                bindings: out var bindings))
        {
            return false;
        }

        Span<byte> constants = stackalloc byte[MeshStencilProjection.ConstantBytes];
        Span<byte> header = stackalloc byte[MeshVertexStreams.HeaderBytes];

        if (!TryReadGuestMemory(
                address: bindings.ConstantsAddress,
                destination: constants)
            || !TryReadGuestMemory(
                address: root,
                destination: header)
            || !MeshUvSelection.TryRead(
                constants: constants,
                selection: out var selection)
            || !MeshVertexStreams.TryReadUvStream(
                header: header,
                streamIndex: selection.ProjectedStream,
                stream: out var stream))
        {
            return false;
        }

        var rented = ArrayPool<byte>.Shared.Rent(minimumLength: bindings.Geometry.Length);

        try
        {
            var meshlets = rented.AsSpan(
                start: 0,
                length: bindings.Geometry.Length);

            if (!TryReadGuestMemory(
                    address: bindings.Geometry.Address,
                    destination: meshlets)
                || !MeshletBuffer.TryGetMaximumVertexReference(
                    data: meshlets,
                    expectedGroups: groups,
                    maximum: out var maximumReference)
                || !MeshStencilUploadLayout.TryGetUvLength(
                    stream: stream,
                    maximumReference: maximumReference,
                    root: root,
                    inputLimit: MeshInputLimit,
                    bytes: out var uvLength))
            {
                return false;
            }

            layout = new MeshStencilUploadLayout(
                GeometryLength: bindings.Geometry.Length,
                UvLength: uvLength);

            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(array: rented);
        }
    }

    private static bool TryFillMeshStencilUpload(
        MeshStencilPreparation preparation,
        in MeshStencilBindings bindings,
        Span<byte> snapshot,
        Span<byte> materials,
        out string? reason)
    {
        reason = null;
        var layout = preparation.Layout;
        var root = preparation.RootAddress;
        Span<byte> constants = stackalloc byte[MeshStencilProjection.ConstantBytes];
        Span<byte> header = stackalloc byte[MeshVertexStreams.HeaderBytes];

        if (snapshot.Length != layout.Capacity
            || materials.Length != bindings.Materials.Length
            || !layout.CanFitGeometry(bytes: bindings.Geometry.Length))
        {
            reason = "invalid retained upload capacity";

            return false;
        }

        if (!TryReadGuestMemory(
                address: bindings.ConstantsAddress,
                destination: constants))
        {
            reason = "constant buffer unreadable";

            return false;
        }

        if (!TryReadGuestMemory(
                address: root,
                destination: header))
        {
            reason = "vertex header unreadable";

            return false;
        }

        if (!TryReadGuestMemory(
                address: bindings.Materials.Address,
                destination: materials))
        {
            reason = "material buffer unreadable";

            return false;
        }

        if (!MeshStencilProjection.TryCreate(
                constants: constants,
                materials: materials,
                header: header,
                projection: out var projection,
                reason: out reason))
        {
            return false;
        }

        if (!MeshVertexStreams.TryReadUvStream(
                header: header,
                streamIndex: (int)projection.UvSelector + 2,
                stream: out var stream))
        {
            reason = $"invalid projected UV stream, selector={projection.UvSelector}";

            return false;
        }

        // The recorded SRV lengths are capacities. Recompute logical lengths from the
        // same geometry bytes that the GPU will read, after the previous segment fence.
        var geometry = snapshot.Slice(
            start: MeshStencilUploadLayout.ConstantsAllocation,
            length: bindings.Geometry.Length);

        if (!TryReadGuestMemory(
                address: bindings.Geometry.Address,
                destination: geometry))
        {
            reason = "meshlet buffer unreadable";

            return false;
        }

        if (!MeshletBuffer.TryGetMaximumVertexReference(
                data: geometry,
                expectedGroups: (int)preparation.Groups,
                maximum: out var maximumReference))
        {
            reason = "meshlet group count or reference range invalid";

            return false;
        }

        if (!MeshStencilUploadLayout.TryGetUvLength(
                stream: stream,
                maximumReference: maximumReference,
                root: root,
                inputLimit: MeshInputLimit,
                bytes: out var uvLength)
            || !layout.CanFitUv(bytes: uvLength))
        {
            reason = $"live UV extent exceeds retained capacity or guest limit: selector={projection.UvSelector}; "
                + $"format={stream.Format}; stride={stream.Stride}; base={stream.BaseOffset}; "
                + $"maximumReference={maximumReference}; required={uvLength}; capacity={layout.UvBytes}";

            return false;
        }

        var uv = snapshot.Slice(
            start: layout.UvOffset,
            length: uvLength);

        if (!TryReadGuestMemory(
                address: root + stream.BaseOffset,
                destination: uv))
        {
            reason = $"projected UV range unreadable: base={stream.BaseOffset}; bytes={uvLength}";

            return false;
        }

        if (!projection.TryValidateVertices(
                meshlets: geometry,
                stream: uv,
                descriptor: stream,
                dispatchGroups: (int)preparation.Groups))
        {
            reason = "meshlet vertex projection invalid or non-finite";

            return false;
        }

        if (!projection.TryWriteHostConstants(
                descriptor: stream,
                groups: (int)preparation.Groups,
                destination: snapshot))
        {
            reason = "host projection constants invalid";

            return false;
        }

        snapshot[MeshStencilProjection.HostConstantBytes..MeshStencilUploadLayout.ConstantsAllocation]
            .Clear();

        var materialCount = BinaryPrimitives.ReadUInt32LittleEndian(source: constants);

        if (preparation.ColorTargets != null
            && !TryWriteMeshColorProbeConstants(
                materials: materials,
                materialCount: materialCount,
                snapshot: snapshot,
                reason: out reason))
        {
            return false;
        }

        // Detect descriptor/header changes during preparation; this is not a substitute
        // for guest synchronization or a complete physical-alias coherence model.
        Span<byte> recheckConstants = stackalloc byte[MeshStencilProjection.ConstantBytes];
        Span<byte> recheckHeader = stackalloc byte[MeshVertexStreams.HeaderBytes];

        if (!TryReadMeshStencilBindings(
                table: preparation.Table,
                nativeBindings: preparation.NativeBindings,
                bindings: out var recheck)
            || recheck != bindings
            || !TryReadGuestMemory(
                address: bindings.ConstantsAddress,
                destination: recheckConstants)
            || !constants.SequenceEqual(other: recheckConstants)
            || !TryReadGuestMemory(
                address: root,
                destination: recheckHeader)
            || !header.SequenceEqual(other: recheckHeader))
        {
            reason = "binding or vertex header/constant metadata changed during snapshot";

            return false;
        }

        // Zero unused capacity on each submission, including final raw SRV word padding.
        snapshot
            .Slice(
                start: MeshStencilUploadLayout.ConstantsAllocation + geometry.Length,
                length: layout.GeometryBytes - geometry.Length)
            .Clear();

        snapshot
            .Slice(
                start: layout.UvOffset + uv.Length,
                length: layout.UvBytes - uv.Length)
            .Clear();

        return true;
    }

    private static bool TryReadMeshStencilBindings(
        ulong table,
        MeshNativeBindingPlan nativeBindings,
        out MeshStencilBindings bindings)
    {
        bindings = default(MeshStencilBindings);

        var lastOffset = Math.Max(
            val1: Math.Max(
                val1: nativeBindings.MaterialOffset,
                val2: nativeBindings.GeometryOffset),
            val2: Math.Max(
                val1: nativeBindings.TextureOffset,
                val2: nativeBindings.ConstantOffset));

        if (table == 0
            || table > ulong.MaxValue - lastOffset - 32
            || !TryDescribeMeshPlacedBuffer(
                handle: table + nativeBindings.MaterialOffset,
                raw: false,
                buffer: out var materials)
            || !TryDescribeMeshPlacedBuffer(
                handle: table + nativeBindings.GeometryOffset,
                raw: true,
                buffer: out var geometry)
            || !TryReadMappingRecord(
                address: table + nativeBindings.ConstantOffset,
                result: out ConstantDescriptor constant)
            || constant.Tag != ConstantTag
            || constant.Size != MeshStencilProjection.ConstantBytes)
        {
            return false;
        }

        bindings = new MeshStencilBindings(
            Materials: materials,
            Geometry: geometry,
            ConstantsAddress: constant.Address);

        return true;
    }

    private static bool TryDescribeMeshPlacedBuffer(
        ulong handle,
        bool raw,
        out MeshGuestBuffer buffer)
    {
        buffer = default(MeshGuestBuffer);

        if (!TryReadMappingRecord(
                address: handle,
                result: out DescriptorToken token)
            || token.Tag != DescriptorTag
            || token.Kind != 70)
        {
            return false;
        }

        DescriptorMetadata? metadata;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(
                key: token.Id,
                value: out metadata);
        }

        if (metadata == null
            || metadata.Kind != 70
            || metadata.Extra is not { Length: 56 } extra
            || metadata.Description is not { Length: 64 } view
            || sizeof(ResourceDescription) != 56)
        {
            return false;
        }

        var desc = MemoryMarshal.Read<ResourceDescription>(source: extra);
        var address = BinaryPrimitives.ReadUInt64LittleEndian(source: view.AsSpan(start: 40));

        var stride = raw
            ? 4UL
            : 304UL;

        if (desc.Dimension != 1
            || desc.Width is 0 or > MeshInputLimit
            || address == 0
            || address > (ulong)nint.MaxValue
            || desc.Width > (ulong)nint.MaxValue - address
            || ReadMeshWord(
                bytes: view,
                offset: 0)
            != (raw
                ? 39U
                : 0U)
            || ReadMeshWord(
                bytes: view,
                offset: 4)
            != 1
            || BinaryPrimitives.ReadUInt64LittleEndian(source: view.AsSpan(start: 16)) != 0
            || ReadMeshWord(
                bytes: view,
                offset: 28)
            != (raw
                ? 0U
                : 304U)
            || ReadMeshWord(
                bytes: view,
                offset: 32)
            != (raw
                ? 1U
                : 0U)
            || ReadMeshWord(
                bytes: view,
                offset: 24)
            * stride
            != desc.Width)
        {
            return false;
        }

        buffer = new MeshGuestBuffer(
            Address: address,
            Length: (int)desc.Width);

        return true;
    }

    private static uint ReadMeshWord(
        ReadOnlySpan<byte> bytes,
        int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[offset..]);
    }

    private static bool RejectMeshStencil(
        string reason)
    {
        Console.Error.WriteLine(value: $"[graphics] IRX-MESH-R5 refused: {reason}.");

        return false;
    }

    private static bool TryWriteMeshColorProbeConstants(
        ReadOnlySpan<byte> materials,
        uint materialCount,
        Span<byte> snapshot,
        out string? reason)
    {
        const int materialBytes = 304;
        const int paletteOffset = 0x64;
        const int opacityOffset = 0xAC;
        reason = null;

        if (materialCount == 0
            || (ulong)materialCount * materialBytes > (ulong)materials.Length
            || snapshot.Length < MeshStencilProjection.HostConstantBytes + 16)
        {
            reason = $"diagnostic palette material range invalid: count={materialCount}; bytes={materials.Length}";

            return false;
        }

        // Diagnostic approximation only. A one-material draw must not read a second
        // record. The prior two-layer approximation remains unchanged for count >= 2.
        var first = ReadMeshWord(
            bytes: materials,
            offset: paletteOffset);

        var second = first;
        var weight = 0.0f;

        if (materialCount >= 2)
        {
            second = ReadMeshWord(
                bytes: materials,
                offset: materialBytes + paletteOffset);

            weight = BinaryPrimitives.ReadSingleLittleEndian(source: materials[(materialBytes + opacityOffset)..]);

            if (!float.IsFinite(f: weight) || weight < 0.0f || weight > 1.0f)
            {
                reason = $"diagnostic second material opacity outside verified range: {weight:R}";

                return false;
            }
        }

        var color = snapshot.Slice(
            start: MeshStencilProjection.HostConstantBytes,
            length: 16);

        for (var component = 0; component < 3; component++)
        {
            var shift = component * 8;
            var a = ((first >> shift) & 255U) / 255.0f;
            var b = ((second >> shift) & 255U) / 255.0f;

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: color[(component * sizeof(float))..],
                value: a + (b - a) * weight);
        }

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: color[12..],
            value: 1.0f);

        return true;
    }

    private static bool IsMeshColorProbeState(
        GraphicsPipelineMetadata metadata)
    {
        if (metadata.State.Count != 8
            || metadata
                .State.Select(selector: static record => record.Kind)
                .Distinct()
                .Count()
            != 8)
        {
            return false;
        }

        foreach (var record in metadata.State)
        {
            if (record.Kind == 21)
            {
                var bytes = record.Bytes;

                if (bytes.Length != 64
                    || ReadMeshWord(
                        bytes: bytes,
                        offset: 0)
                    != 21
                    || ReadMeshWord(
                        bytes: bytes,
                        offset: 4)
                    != 0
                    || ReadMeshWord(
                        bytes: bytes,
                        offset: 8)
                    != 0
                    || ReadMeshWord(
                        bytes: bytes,
                        offset: 12)
                    != 8
                    || ReadMeshWord(
                        bytes: bytes,
                        offset: 16)
                    != 0
                    || bytes[20] != 255
                    || bytes[21] != 0
                    || ReadMeshWord(
                        bytes: bytes,
                        offset: 56)
                    != 0)
                {
                    return false;
                }

                for (var face = 24; face <= 40; face += 16)
                {
                    if (ReadMeshWord(
                            bytes: bytes,
                            offset: face)
                        != 1
                        || ReadMeshWord(
                            bytes: bytes,
                            offset: face + 4)
                        != 1
                        || ReadMeshWord(
                            bytes: bytes,
                            offset: face + 8)
                        != 1
                        || ReadMeshWord(
                            bytes: bytes,
                            offset: face + 12)
                        != 8)
                    {
                        return false;
                    }
                }

                continue;
            }

            var expected = record.Kind switch
            {
                8 => "B16CD535827E38638648A7E9E800758FB23B7C226FF56FDA68D5EEE4EBDF2FEE",
                9 => "608F0C3B9C90916263BD2827439494A8C48BACBA1976961298B3D9F547DC6BC0",
                10 => "242741128D92190FF943DE3B7CC6D1B8A40A761681431832F9B7516CB59FB10A",
                14 => "97A41570C2C86ACE150DAC6053CF44A586205034B583B2A39B3BDF8C4414C579",
                15 => "292CD5A1C86C9A8CB11DF0C8295CFA68AB43026326B83002AFFA9FDA6991552D",
                16 => "5EB6DA0E0E522104C6D50B0748E6893762F7F2C00A7163A46CCBB535BFD61A0D",
                17 => "22840BC055753E10B21378EB09502903DAD67937C6A17364D32966E82AF65671",
                var _ => null
            };

            if (!PipelineStateIdentity.Matches(
                    kind: record.Kind,
                    bytes: record.Bytes,
                    expected: expected))
            {
                return RejectMeshStencil(
                    reason: $"color PSO kind={record.Kind}; expected={expected}; "
                    + $"canonical={PipelineStateIdentity.CanonicalHash(kind: record.Kind, bytes: record.Bytes)}");
            }
        }

        return true;
    }

    private static bool IsMeshStencilState(
        GraphicsPipelineMetadata metadata,
        out byte writeMask)
    {
        writeMask = 0;

        if (metadata.State.Count != 8)
        {
            return false;
        }

        var seen = 0U;
        byte admittedMask = 0;

        foreach (var record in metadata.State)
        {
            if (record.Kind >= 32 || (seen & (1U << (int)record.Kind)) != 0)
            {
                return false;
            }

            seen |= 1U << (int)record.Kind;

            var expected = record.Kind switch
            {
                8 => "6DA3C4D2A5465CD61543B7482D6ACC510536DBCE13D3220917ABD74EC29B3B07",
                9 => "608F0C3B9C90916263BD2827439494A8C48BACBA1976961298B3D9F547DC6BC0",
                10 => "242741128D92190FF943DE3B7CC6D1B8A40A761681431832F9B7516CB59FB10A",
                14 => "97A41570C2C86ACE150DAC6053CF44A586205034B583B2A39B3BDF8C4414C579",
                15 => "AB65B20171BBC1CEA0CB66ACA6044382B44285EBFAED35FB07E9896F02D5C218",
                16 => "BE0FDBADF6D54B8BA0FCA4F43574B8F5B74526107AA1DCC58706B32066F9A8E7",
                17 => "22840BC055753E10B21378EB09502903DAD67937C6A17364D32966E82AF65671",
                var _ => null
            };

            if (record.Kind == 21)
            {
                if (!MeshStencilStateContract.TryReadWriteMask(
                        state: record.Bytes,
                        writeMask: out admittedMask))
                {
                    return RejectMeshStencil(
                        reason: "stencil state requires disabled depth, always/replace and a single write bit");
                }
            }
            else if (!PipelineStateIdentity.Matches(
                         kind: record.Kind,
                         bytes: record.Bytes,
                         expected: expected))
            {
                return RejectMeshStencil(
                    reason: $"stencil PSO kind={record.Kind}; expected={expected}; "
                    + $"canonical={PipelineStateIdentity.CanonicalHash(kind: record.Kind, bytes: record.Bytes)}");
            }
        }

        const uint required = (1U << 8)
            | (1U << 9)
            | (1U << 10)
            | (1U << 14)
            | (1U << 15)
            | (1U << 16)
            | (1U << 17)
            | (1U << 21);

        if (seen != required || admittedMask == 0)
        {
            return false;
        }

        writeMask = admittedMask;

        return true;
    }

    private static void WriteMeshRawSrv(
        ID3D12Resource* resource,
        D3D12_CPU_DESCRIPTOR_HANDLE cpu,
        int offset,
        int bytes)
    {
        const uint shaderComponentMapping = 5768;

        var view = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS,
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_BUFFER,
            Shader4ComponentMapping = shaderComponentMapping
        };

        view.Anonymous.Buffer = new D3D12_BUFFER_SRV
        {
            FirstElement = (ulong)offset / sizeof(uint),
            NumElements = (uint)bytes / sizeof(uint),
            Flags = D3D12_BUFFER_SRV_FLAGS.D3D12_BUFFER_SRV_FLAG_RAW
        };

        _host->CreateShaderResourceView(
            pResource: resource,
            pDesc: &view,
            DestDescriptor: cpu);
    }

    private static (nint Root, nint Pipeline) CreateMeshStencilPipeline(
        bool colorPass,
        byte writeMask)
    {
        if (colorPass
                ? writeMask != 0
                : !MeshStencilStateContract.TryGetPipelineIndex(
                    writeMask: writeMask,
                    index: out var _))
        {
            return default((nint Root, nint Pipeline));
        }

        var path = Environment.GetEnvironmentVariable(variable: "IRX_MESH_STENCIL_DXIL");

        if (_host == null || string.IsNullOrWhiteSpace(value: path) || !File.Exists(path: path))
        {
            RejectMeshStencil(reason: "IRX_MESH_STENCIL_DXIL must identify the locally compiled R4 shader");

            return default((nint Root, nint Pipeline));
        }

        var options = new D3D12_FEATURE_DATA_D3D12_OPTIONS7();

        var capability = (int)_host->CheckFeatureSupport(
            Feature: D3D12_FEATURE.D3D12_FEATURE_D3D12_OPTIONS7,
            pFeatureSupportData: &options,
            FeatureSupportDataSize: (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS7));

        if (capability < 0 || (uint)options.MeshShaderTier == 0)
        {
            RejectMeshStencil(reason: $"mesh shader tier unsupported: 0x{capability:X8}");

            return default((nint Root, nint Pipeline));
        }

        Console.Error.WriteLine(value: $"[graphics] IRX-MESH-R5 mesh shader tier={(uint)options.MeshShaderTier}.");
        byte[] shader;

        try
        {
            var info = new FileInfo(fileName: path);

            if (info.Length is < 32 or > MeshInputLimit)
            {
                return default((nint Root, nint Pipeline));
            }

            shader = File.ReadAllBytes(path: path);
        }
        catch (IOException exception)
        {
            RejectMeshStencil(reason: exception.Message);

            return default((nint Root, nint Pipeline));
        }
        catch (UnauthorizedAccessException exception)
        {
            RejectMeshStencil(reason: exception.Message);

            return default((nint Root, nint Pipeline));
        }

        if (shader.Length is < 32 or > MeshInputLimit
            || !shader
                .AsSpan(
                    start: 0,
                    length: 4)
                .SequenceEqual(other: "DXBC"u8))
        {
            return default((nint Root, nint Pipeline));
        }

        byte[]? pixelShader = null;

        if (colorPass)
        {
            var pixelPath = Environment.GetEnvironmentVariable(variable: "IRX_MESH_COLOR_DXIL");

            try
            {
                if (string.IsNullOrWhiteSpace(value: pixelPath)
                    || !File.Exists(path: pixelPath)
                    || new FileInfo(fileName: pixelPath).Length is < 32 or > MeshInputLimit)
                {
                    RejectMeshStencil(reason: "IRX_MESH_COLOR_DXIL must identify the compiled diagnostic pixel shader");

                    return default((nint Root, nint Pipeline));
                }

                pixelShader = File.ReadAllBytes(path: pixelPath);

                if (pixelShader.Length is < 32 or > MeshInputLimit
                    || !pixelShader
                        .AsSpan(
                            start: 0,
                            length: 4)
                        .SequenceEqual(other: "DXBC"u8))
                {
                    return default((nint Root, nint Pipeline));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                RejectMeshStencil(reason: exception.Message);

                return default((nint Root, nint Pipeline));
            }
        }

        var range = new D3D12_DESCRIPTOR_RANGE1
            { RangeType = 0, NumDescriptors = 2, Flags = (D3D12_DESCRIPTOR_RANGE_FLAGS)2 };

        var parameters = stackalloc D3D12_ROOT_PARAMETER1[2];
        parameters[0] = new D3D12_ROOT_PARAMETER1 { ParameterType = 0 };

        parameters[0].Anonymous.DescriptorTable = new D3D12_ROOT_DESCRIPTOR_TABLE1
        {
            NumDescriptorRanges = 1, pDescriptorRanges = &range
        };

        parameters[1] = new D3D12_ROOT_PARAMETER1 { ParameterType = (D3D12_ROOT_PARAMETER_TYPE)2 };

        parameters[1].Anonymous.Descriptor = new D3D12_ROOT_DESCRIPTOR1
            { ShaderRegister = 0, Flags = (D3D12_ROOT_DESCRIPTOR_FLAGS)2 };

        var signature = new D3D12_VERSIONED_ROOT_SIGNATURE_DESC { Version = (D3D_ROOT_SIGNATURE_VERSION)2 };
        signature.Anonymous.Desc_1_1 = new D3D12_ROOT_SIGNATURE_DESC1 { NumParameters = 2, pParameters = parameters };
        nint blob = 0, errors = 0;
        void* root = null;
        void* device2 = null;
        void* pipeline = null;

        try
        {
            var hr = SerializeWorkbenchRoot(
                description: &signature,
                blob: &blob,
                errors: &errors);

            if (hr < 0 || blob == 0)
            {
                RejectMeshStencil(reason: $"root serialization 0x{hr:X8}");

                return default((nint Root, nint Pipeline));
            }

            var rootBytes = ReadShaderBlob(
                blob: blob,
                limit: MaximumRootSignatureBytes);

            var rootId = RootSignatureId;

            fixed (byte* p = rootBytes)
            {
                hr = CreateWorkbenchRootSignature(
                    nodes: 0,
                    data: p,
                    size: (nuint)rootBytes.Length,
                    iid: &rootId,
                    root: &root);
            }

            if (hr < 0 || root == null)
            {
                RejectMeshStencil(reason: $"root creation 0x{hr:X8}");

                return default((nint Root, nint Pipeline));
            }

            var device2Id = new Guid(g: "30baa41e-b15b-475c-a0bb-1af5c5b64328");

            hr = _host->QueryInterface(
                riid: &device2Id,
                ppvObject: &device2);

            if (hr < 0 || device2 == null)
            {
                RejectMeshStencil(reason: $"ID3D12Device2 0x{hr:X8}");

                return default((nint Root, nint Pipeline));
            }

            var streamWords = stackalloc ulong[MeshPsoCapacity / sizeof(ulong)];
            var stream = (byte*)streamWords;

            new Span<byte>(
                pointer: stream,
                length: MeshPsoCapacity).Clear();

            var length = 0;

            var face = new D3D12_DEPTH_STENCILOP_DESC
            {
                StencilFailOp = (D3D12_STENCIL_OP)1, StencilDepthFailOp = (D3D12_STENCIL_OP)1,
                StencilPassOp = (D3D12_STENCIL_OP)(colorPass
                    ? 1
                    : 3),
                StencilFunc = (D3D12_COMPARISON_FUNC)8
            };

            var depth = new D3D12_DEPTH_STENCIL_DESC1
            {
                DepthFunc = (D3D12_COMPARISON_FUNC)8, StencilEnable = !colorPass, StencilReadMask = 255,
                StencilWriteMask = writeMask, FrontFace = face, BackFace = face
            };

            var raster = new D3D12_RASTERIZER_DESC
            {
                FillMode = (D3D12_FILL_MODE)3, CullMode = (D3D12_CULL_MODE)1,
                FrontCounterClockwise = true, DepthClipEnable = true
            };

            var formats = default(D3D12_RT_FORMAT_ARRAY);
            var blend = new D3D12_BLEND_DESC { IndependentBlendEnable = true };

            if (colorPass)
            {
                formats.NumRenderTargets = 5;

                for (var slot = 0; slot < 8; slot++)
                {
                    if (slot < 5)
                    {
                        formats.RTFormats[slot] = (DXGI_FORMAT)(slot == 0
                            ? 29
                            : 28);
                    }

                    blend.RenderTarget[slot] = new D3D12_RENDER_TARGET_BLEND_DESC
                    {
                        SrcBlend = (D3D12_BLEND)2, DestBlend = (D3D12_BLEND)1,
                        BlendOp = (D3D12_BLEND_OP)1, SrcBlendAlpha = (D3D12_BLEND)2,
                        DestBlendAlpha = (D3D12_BLEND)1, BlendOpAlpha = (D3D12_BLEND_OP)1,
                        LogicOp = (D3D12_LOGIC_OP)4, RenderTargetWriteMask = (byte)(slot == 0
                            ? 15
                            : 0)
                    };
                }
            }

            fixed (byte* code = shader)
            {
                fixed (byte* pixel = pixelShader)
                {
                    // D3D12 stream subobjects begin at pointer alignment; pointer-bearing payloads
                    // start at +8, fixed-function payloads at +4. No IA layout.
                    AppendMeshPso(
                        stream: stream,
                        length: ref length,
                        kind: 0,
                        payload: (nint)root,
                        offset: 8);

                    AppendMeshPso(
                        stream: stream,
                        length: ref length,
                        kind: 25,
                        payload: new D3D12_SHADER_BYTECODE
                        {
                            pShaderBytecode = code, BytecodeLength = (nuint)shader.Length
                        },
                        offset: 8);

                    if (colorPass)
                    {
                        AppendMeshPso(
                            stream: stream,
                            length: ref length,
                            kind: 2,
                            payload: new D3D12_SHADER_BYTECODE
                            {
                                pShaderBytecode = pixel, BytecodeLength = (nuint)pixelShader!.Length
                            },
                            offset: 8);

                        AppendMeshPso(
                            stream: stream,
                            length: ref length,
                            kind: 8,
                            payload: blend);
                    }

                    AppendMeshPso(
                        stream: stream,
                        length: ref length,
                        kind: 9,
                        payload: uint.MaxValue);

                    AppendMeshPso(
                        stream: stream,
                        length: ref length,
                        kind: 10,
                        payload: raster);

                    AppendMeshPso(
                        stream: stream,
                        length: ref length,
                        kind: 14,
                        payload: 3U);

                    AppendMeshPso(
                        stream: stream,
                        length: ref length,
                        kind: 15,
                        payload: formats);

                    AppendMeshPso(
                        stream: stream,
                        length: ref length,
                        kind: 16,
                        payload: colorPass
                            ? 0U
                            : 20U);

                    AppendMeshPso(
                        stream: stream,
                        length: ref length,
                        kind: 17,
                        payload: new DXGI_SAMPLE_DESC { Count = 1 });

                    AppendMeshPso(
                        stream: stream,
                        length: ref length,
                        kind: 21,
                        payload: depth);

                    var desc = new D3D12_PIPELINE_STATE_STREAM_DESC
                    {
                        SizeInBytes = (nuint)length, pPipelineStateSubobjectStream = stream
                    };

                    var id = PipelineId;

                    hr = CreateWorkbenchStreamPipeline(
                        device: (ID3D12Device2*)device2,
                        description: &desc,
                        iid: &id,
                        pipeline: &pipeline,
                        diagnostic: true);
                }
            }

            Console.Error.WriteLine(
                value: $"[graphics] IRX-MESH-R5 host PSO: HRESULT=0x{hr:X8}; created={pipeline != null}; "
                + $"color={colorPass}; stencilWriteMask=0x{writeMask:X2}.");

            if (hr < 0 || pipeline == null)
            {
                return default((nint Root, nint Pipeline));
            }

            var result = ((nint)root, (nint)pipeline);
            root = pipeline = null;

            return result;
        }
        finally
        {
            ReleaseHostObject(value: (nint)pipeline);
            ReleaseHostObject(value: (nint)device2);
            ReleaseHostObject(value: (nint)root);
            ReleaseHostObject(value: errors);
            ReleaseHostObject(value: blob);
        }
    }

    private static void AppendMeshPso<T>(
        byte* stream,
        ref int length,
        uint kind,
        T payload,
        int offset = 4)
        where T : unmanaged
    {
        var bytes = (offset + sizeof(T) + 7) & ~7;

        if (length > MeshPsoCapacity - bytes)
        {
            Environment.FailFast(message: "[graphics] Mesh pipeline stream budget exceeded.");
        }

        Unsafe.WriteUnaligned(
            destination: stream + length,
            value: kind);

        Unsafe.WriteUnaligned(
            destination: stream + length + offset,
            value: payload);

        length += bytes;
    }

    private sealed class MeshInputUnavailable(
        string reason) : Exception(message: reason)
    {
    }
}
