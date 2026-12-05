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
    private static readonly Guid MeshList6Id = new("c3827890-e548-4cfa-96cf-5689a9370f80");
    private static readonly bool EnableMeshStencilProbe =
        Environment.GetEnvironmentVariable("IRX_PROBE_MESH_STENCIL") == "1";
    private static readonly bool EnableMeshColorProbe =
        Environment.GetEnvironmentVariable("IRX_PROBE_MESH_COLOR") == "1";
    private static readonly Lazy<(nint Root, nint Pipeline)>[] MeshStencilPipelines =
        CreateMeshStencilPipelines();
    private static readonly Lazy<(nint Root, nint Pipeline)> MeshColorProbePipeline =
        new(() => CreateMeshStencilPipeline(true, 0));
    private static MeshNativeBindingPlan? _meshNativeBindings;

    private static Lazy<(nint Root, nint Pipeline)>[] CreateMeshStencilPipelines()
    {
        // One immutable PSO per stencil bit, created only on first use. The
        // dynamic stencil reference is deliberately not part of the cache key.
        var pipelines = new Lazy<(nint Root, nint Pipeline)>[MeshStencilStateContract.BitCount];

        for (var bit = 0; bit < pipelines.Length; bit++)
        {
            var writeMask = (byte)(1U << bit);
            pipelines[bit] = new Lazy<(nint Root, nint Pipeline)>(() => CreateMeshStencilPipeline(false, writeMask));
        }

        return pipelines;
    }

    private static (nint Root, nint Pipeline) GetMeshStencilPipeline(byte writeMask)
    {
        if (!MeshStencilStateContract.TryGetPipelineIndex(writeMask, out var index))
        {
            return default;
        }

        return MeshStencilPipelines[index].Value;
    }

    private static MeshNativeBindingPlan? GetMeshNativeBindings(GraphicsPipelineMetadata metadata)
    {
        var existing = Volatile.Read(ref _meshNativeBindings);

        if (existing != null)
        {
            return existing;
        }

        // Caller has already verified both full shader container hashes.
        var stage = metadata.Shaders.Single(static shader => shader.Stage == 24);

        try
        {
            var programs = NativeProgramReader.Read(ShaderContainer.Parse(stage.Container.Bytes));

            if (programs.Count != 1 ||
                !MeshNativeBindingPlan.TryCreate(NativeBindingMetadata.ReadArchiveResources(programs[0].UsedResources),
                    out var plan) || plan == null)
            {
                return null;
            }

            _ = Interlocked.CompareExchange(ref _meshNativeBindings, plan, null);
            Console.Error.WriteLine(
                $"[graphics] IRX-MESH binding metadata: table={plan.TableSlot}; material={plan.MaterialOffset}; " +
                $"geometry={plan.GeometryOffset}; texture={plan.TextureOffset}; constants={plan.ConstantOffset}; rootSRV={plan.RootSrvSlot}.");

            return Volatile.Read(ref _meshNativeBindings);
        }
        catch (InvalidDataException exception)
        {
            RejectMeshStencil(exception.Message);

            return null;
        }
    }

    private static bool TryRecordMeshStencil(nint self, uint x, uint y, uint z)
    {
        var state = StateFor(self);
        GraphicsPipelineMetadata? metadata;

        lock (PipelineGate)
        {
            _ = GraphicsPipelines.TryGetValue(state.Pipeline, out metadata);
        }

        if (metadata == null || metadata.Root != state.Graphics.Signature || !metadata.CompleteStream ||
            metadata.Shaders.Count != 2 ||
            !metadata.Shaders.Any(static s => s.Stage == 24 && s.Hash == CapturedMeshHash) ||
            !metadata.Shaders.Any(static s => s.Stage == 2 && s.Hash == CapturedMeshPixelHash))
        {
            return false;
        }

        if (!EnableMeshStencilProbe)
        {
            return RejectMeshStencil("set IRX_PROBE_MESH_STENCIL=1 to enable the diagnostic stencil-only renderer");
        }

        var colorPass = state.Targets.Length == 5 && !state.Depth.HasValue;
        var stencil = state.Stencil ?? 0;
        byte stencilWriteMask = 0;

        if (_host == null || Host(self) == 0 || *(uint*)(self + 0x10) != 0 || x is 0 or > 65535 ||
            y != 1 || z != 1 || state.Viewports is not [var viewport] || state.Scissors is not [var scissor])
        {
            return RejectMeshStencil("unsupported host, command list, groups, viewport or scissor");
        }

        if (state.MemoryBoundaries.Count >= MaximumMemoryOperations - 1 ||
            state.HostViews.Count > MaximumCommandHostViews - (colorPass ? 7 : 4))
        {
            return RejectMeshStencil(
                $"command budget: boundaries={state.MemoryBoundaries.Count}; hostViews={state.HostViews.Count}");
        }

        if (colorPass)
        {
            if (!EnableMeshColorProbe)
            {
                return RejectMeshStencil("IRX_PROBE_MESH_COLOR=1 is required for the color diagnostic");
            }

            if (!IsMeshColorProbeState(metadata))
            {
                return RejectMeshStencil("color diagnostic fixed state differs (see PSO identity evidence)");
            }
        }
        else if (state.Targets.Length != 0 || !state.Depth.HasValue || !state.Stencil.HasValue ||
                 stencil > byte.MaxValue || !IsMeshStencilState(metadata, out stencilWriteMask))
        {
            return RejectMeshStencil("stencil diagnostic attachments, reference or fixed state differ");
        }

        var nativeBindings = GetMeshNativeBindings(metadata);

        if (nativeBindings == null || !state.Graphics.Tables.TryGetValue(nativeBindings.TableSlot, out var table) ||
            !state.Graphics.Views.TryGetValue(nativeBindings.RootSrvSlot, out var rootView) || rootView.Kind != 1)
        {
            return RejectMeshStencil("recording-time native table or root SRV binding");
        }

        if (!TryPlanMeshStencilUpload(table, nativeBindings, rootView.Address, (int)x, out var layout))
        {
            return RejectMeshStencil($"recording-time mesh upload range: groups={x}; table=0x{table:X}; " +
                                     $"root=0x{rootView.Address:X}; stencilMask=0x{stencilWriteMask:X2}");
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

            if (viewport.TopLeftX != 0 || viewport.TopLeftY != 0 || viewport.MinDepth != 0 ||
                viewport.MaxDepth != 1 || !float.IsFinite(viewport.Width) || !float.IsFinite(viewport.Height) ||
                viewport.Width is < 1 or > 16384 || viewport.Height is < 1 or > 16384 ||
                viewport.Width != MathF.Truncate(viewport.Width) || viewport.Height != MathF.Truncate(viewport.Height)
                ||
                scissor.left != 0 || scissor.top != 0 || scissor.right != (int)viewport.Width ||
                scissor.bottom != (int)viewport.Height ||
                !TryResolveColorPassAttachments(self, state.Targets, formats, (uint)viewport.Width,
                    (uint)viewport.Height, 0, 0, colorAttachments, true))
            {
                return RejectMeshStencil("decoration color target format, alias or selected mip extent differs");
            }

            targetHost = colorAttachments[0].Host;
            targetResource = colorAttachments[0].Resource;
        }
        else if (state.Depth is not { } depth ||
                 !TryResolveClear(self, depth, 21, out targetHost, out targetView, out var targetFormat,
                     out targetResource, true) || targetFormat != 20 ||
                 !IsFullEntityMaskDraw(((ResourceObject*)targetResource)->Description, viewport, scissor))
        {
            return RejectMeshStencil("depth-stencil attachment or viewport");
        }

        var generation = ((ResourceObject*)targetResource)->Generation;
        var pipeline = colorPass ? MeshColorProbePipeline.Value : GetMeshStencilPipeline(stencilWriteMask);

        if (pipeline.Root == 0 || pipeline.Pipeline == 0)
        {
            return RejectMeshStencil("host mesh PSO unavailable");
        }

        var capacity = layout.Capacity;

        if ((ulong)capacity > UploadBudget || state.UploadBytes > UploadBudget - (ulong)capacity)
        {
            return RejectMeshStencil("command upload budget");
        }

        nint upload = 0, heap = 0;
        void* list6 = null;

        try
        {
            if (!CreateIndexedUiHeap(0, 2, out heap) ||
                CreateHostResource(HostBufferDescription((ulong)capacity), 2, GenericRead, &upload) < 0 || upload == 0)
            {
                return RejectMeshStencil("upload allocation or descriptor heap");
            }

            var resource = (ID3D12Resource*)upload;
            var nativeHeap = (ID3D12DescriptorHeap*)heap;
            var cpu = nativeHeap->GetCPUDescriptorHandleForHeapStart();
            var gpu = nativeHeap->GetGPUDescriptorHandleForHeapStart();
            var address = resource->GetGPUVirtualAddress();
            var increment = _host->GetDescriptorHandleIncrementSize(0);

            if (cpu.ptr == 0 || gpu.ptr == 0 || address == 0 || (address & 255) != 0 || increment == 0)
            {
                return RejectMeshStencil("invalid host descriptor or GPU address");
            }

            WriteMeshRawSrv(resource, cpu, MeshStencilUploadLayout.ConstantsAllocation, layout.GeometryBytes);
            cpu.ptr += increment;
            WriteMeshRawSrv(resource, cpu, layout.UvOffset, layout.UvBytes);

            // The command list owns both allocations until its normal reset/fence lifecycle.
            var ownedUpload = upload;
            state.HostViews.Add(upload);
            state.HostViews.Add(heap);
            state.UploadBytes += (ulong)capacity;
            upload = heap = 0;

            // Re-read and validate after the preceding segment has completed. Refuse changed lengths;
            // descriptors were sized at recording, and no snapshot is reused across submissions.
            var preparation = new MeshStencilPreparation(targetResource, generation, targetHost, ownedUpload,
                table, rootView.Address, x, layout, nativeBindings, colorPass ? colorAttachments.ToArray() : null);

            SealMemoryBoundary(self, state, null, null, meshPreparation: preparation);

            var list = Host(self);
            var commands = (ID3D12GraphicsCommandList*)list;
            var iid = MeshList6Id;
            var hr = (int)commands->QueryInterface(&iid, &list6);

            if (hr < 0 || list6 == null)
            {
                Environment.FailFast($"[graphics] Mesh stencil list6 query failed: 0x{hr:X8}.");
            }

            var dsv = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = targetView };
            commands->SetDescriptorHeaps(1, &nativeHeap);
            commands->SetPipelineState((ID3D12PipelineState*)pipeline.Pipeline);
            commands->SetGraphicsRootSignature((ID3D12RootSignature*)pipeline.Root);
            commands->SetGraphicsRootDescriptorTable(0, gpu);
            commands->SetGraphicsRootConstantBufferView(1, address);
            commands->RSSetViewports(1, &viewport);
            commands->RSSetScissorRects(1, &scissor);

            if (colorPass)
            {
                BindColorPassAttachments(list, colorAttachments, null);
            }
            else
            {
                TransitionHostResource(list, targetHost, 0, 0x10);
                commands->OMSetStencilRef(stencil);
                commands->OMSetRenderTargets(0, null, false, &dsv);
            }

            RecordHostGpuCommand(self,
                colorPass ? "Mesh color diagnostic DispatchMesh" : "Mesh stencil diagnostic DispatchMesh");
            ((ID3D12GraphicsCommandList6*)list6)->DispatchMesh(x, y, z);

            if (colorPass)
            {
                // Diagnostic producer is tracked separately at its completion fence.
                FinishColorPassAttachments(list, state, colorAttachments, 0);
                Console.Error.WriteLine($"[graphics] IRX-MESH-R7 color diagnostic recorded: groups={x}; " +
                                        $"extent={viewport.Width}x{viewport.Height}; mip={colorAttachments[0].Subresource}; material sampling omitted.");
            }
            else
            {
                commands->OMSetRenderTargets(0, null, false, null);
                TransitionHostResource(list, targetHost, 0x10, 0);
            }

            // Do not publish a resource-wide writer for incomplete diagnostic translations.
            SealMemoryBoundary(self, state, null, null, meshComplete: true);

            if (!colorPass)
            {
                Console.Error.WriteLine(
                    $"[graphics] Mesh stencil DispatchMesh recorded (groups={x}, stencil-only diagnostic); " +
                    $"writeMask=0x{stencilWriteMask:X2}; reference=0x{stencil:X2}.");
            }

            return true;
        }
        finally
        {
            ReleaseHostObject((nint)list6);
            ReleaseHostObject(upload);
            ReleaseHostObject(heap);
        }
    }

    private sealed class MeshInputUnavailable(string reason) : Exception(reason)
    {
    }

    private static void PrepareMeshStencil(nint queue, MeshStencilPreparation preparation)
    {
        if (!IsResource(preparation.TargetResource) ||
            ((ResourceObject*)preparation.TargetResource)->Generation != preparation.TargetGeneration ||
            ((ResourceObject*)preparation.TargetResource)->HostResource != preparation.TargetHost)
        {
            Environment.FailFast("[graphics] Mesh stencil target generation or host backing changed.");
        }

        var writer = GetResourceWriterQueue(preparation.TargetResource);

        // Selected color subresources are checked below; do not assume mip zero.
        if ((writer != 0 && writer != queue) ||
            HasConflictingDiagnosticWriter(preparation.TargetResource,
                preparation.ColorTargets is { Length: > 0 } targetsForWriter ? targetsForWriter[0].Subresource : 1U,
                queue))
        {
            Environment.FailFast("[graphics] Mesh target has an unresolved cross-queue writer.");
        }

        if (preparation.ColorTargets is { } targets)
        {
            foreach (var target in targets)
            {
                if (!IsResource(target.Resource) ||
                    ((ResourceObject*)target.Resource)->Generation != target.ResourceGeneration ||
                    ((ResourceObject*)target.Resource)->HostResource != target.Host)
                {
                    Environment.FailFast("[graphics] Mesh color attachment backing changed.");
                }

                var resourceWriter = GetResourceWriterQueue(target.Resource);
                var subresourceWriter = GetColorSubresourceWriter(target.Resource, target.Subresource);

                if ((resourceWriter != 0 && resourceWriter != queue) ||
                    (subresourceWriter != 0 && subresourceWriter != queue))
                {
                    Environment.FailFast("[graphics] Mesh color attachment has an unresolved cross-queue writer.");
                }
            }
        }

        if (!TryReadMeshStencilBindings(preparation.Table, preparation.NativeBindings, out var bindings))
        {
            throw new MeshInputUnavailable(
                "Mesh submission refused: material, geometry or constant descriptor unavailable.");
        }

        if (!preparation.Layout.CanFitGeometry(bindings.Geometry.Length))
        {
            throw new MeshInputUnavailable($"Mesh submission refused: geometry length={bindings.Geometry.Length}; " +
                                           $"retained capacity={preparation.Layout.GeometryBytes}; groups={preparation.Groups}.");
        }

        var layout = preparation.Layout;
        var rented = ArrayPool<byte>.Shared.Rent(layout.Capacity + bindings.Materials.Length);

        try
        {
            var snapshot = rented.AsSpan(0, layout.Capacity);
            var materials = rented.AsSpan(layout.Capacity, bindings.Materials.Length);

            if (!TryFillMeshStencilUpload(preparation, bindings, snapshot, materials, out var reason))
            {
                throw new MeshInputUnavailable($"Mesh submission refused: {reason}; " +
                                               $"color={preparation.ColorTargets != null}; groups={preparation.Groups}; " +
                                               $"table=0x{preparation.Table:X}; root=0x{preparation.RootAddress:X}; " +
                                               $"geometryBytes={bindings.Geometry.Length}; materialBytes={bindings.Materials.Length}; " +
                                               $"recordedGeometry={layout.GeometryLength}; recordedUv={layout.UvLength}; " +
                                               $"geometryCapacity={layout.GeometryBytes}; uvCapacity={layout.UvBytes}.");
            }

            MapPlanarColorUpload(preparation.Upload, snapshot);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }

        TraceGraphicsSuccess(
            $"[graphics] Mesh stencil upload prepared (groups={preparation.Groups}, bytes={layout.Capacity}).");
    }

    private static bool TryPlanMeshStencilUpload(ulong table, MeshNativeBindingPlan nativeBindings, ulong root,
        int groups, out MeshStencilUploadLayout layout)
    {
        layout = default;

        if (!TryReadMeshStencilBindings(table, nativeBindings, out var bindings))
        {
            return false;
        }

        Span<byte> constants = stackalloc byte[MeshStencilProjection.ConstantBytes];
        Span<byte> header = stackalloc byte[MeshVertexStreams.HeaderBytes];

        if (!TryReadGuestMemory(bindings.ConstantsAddress, constants) || !TryReadGuestMemory(root, header) ||
            !MeshUvSelection.TryRead(constants, out var selection) ||
            !MeshVertexStreams.TryReadUvStream(header, selection.ProjectedStream, out var stream))
        {
            return false;
        }

        var rented = ArrayPool<byte>.Shared.Rent(bindings.Geometry.Length);

        try
        {
            var meshlets = rented.AsSpan(0, bindings.Geometry.Length);

            if (!TryReadGuestMemory(bindings.Geometry.Address, meshlets) ||
                !MeshletBuffer.TryGetMaximumVertexReference(meshlets, groups, out var maximumReference) ||
                !MeshStencilUploadLayout.TryGetUvLength(stream, maximumReference, root, MeshInputLimit,
                    out var uvLength))
            {
                return false;
            }

            layout = new MeshStencilUploadLayout(bindings.Geometry.Length, uvLength);

            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static bool TryFillMeshStencilUpload(MeshStencilPreparation preparation, in MeshStencilBindings bindings,
        Span<byte> snapshot, Span<byte> materials, out string? reason)
    {
        reason = null;
        var layout = preparation.Layout;
        var root = preparation.RootAddress;
        Span<byte> constants = stackalloc byte[MeshStencilProjection.ConstantBytes];
        Span<byte> header = stackalloc byte[MeshVertexStreams.HeaderBytes];

        if (snapshot.Length != layout.Capacity || materials.Length != bindings.Materials.Length ||
            !layout.CanFitGeometry(bindings.Geometry.Length))
        {
            reason = "invalid retained upload capacity";

            return false;
        }

        if (!TryReadGuestMemory(bindings.ConstantsAddress, constants))
        {
            reason = "constant buffer unreadable";

            return false;
        }

        if (!TryReadGuestMemory(root, header))
        {
            reason = "vertex header unreadable";

            return false;
        }

        if (!TryReadGuestMemory(bindings.Materials.Address, materials))
        {
            reason = "material buffer unreadable";

            return false;
        }

        if (!MeshStencilProjection.TryCreate(constants, materials, header, out var projection, out reason))
        {
            return false;
        }

        if (!MeshVertexStreams.TryReadUvStream(header, (int)projection.UvSelector + 2, out var stream))
        {
            reason = $"invalid projected UV stream, selector={projection.UvSelector}";

            return false;
        }

        // The recorded SRV lengths are capacities. Recompute logical lengths from the
        // same geometry bytes that the GPU will read, after the previous segment fence.
        var geometry = snapshot.Slice(MeshStencilUploadLayout.ConstantsAllocation, bindings.Geometry.Length);

        if (!TryReadGuestMemory(bindings.Geometry.Address, geometry))
        {
            reason = "meshlet buffer unreadable";

            return false;
        }

        if (!MeshletBuffer.TryGetMaximumVertexReference(geometry, (int)preparation.Groups, out var maximumReference))
        {
            reason = "meshlet group count or reference range invalid";

            return false;
        }

        if (!MeshStencilUploadLayout.TryGetUvLength(stream, maximumReference, root, MeshInputLimit, out var uvLength) ||
            !layout.CanFitUv(uvLength))
        {
            reason = $"live UV extent exceeds retained capacity or guest limit: selector={projection.UvSelector}; " +
                     $"format={stream.Format}; stride={stream.Stride}; base={stream.BaseOffset}; " +
                     $"maximumReference={maximumReference}; required={uvLength}; capacity={layout.UvBytes}";

            return false;
        }

        var uv = snapshot.Slice(layout.UvOffset, uvLength);

        if (!TryReadGuestMemory(root + stream.BaseOffset, uv))
        {
            reason = $"projected UV range unreadable: base={stream.BaseOffset}; bytes={uvLength}";

            return false;
        }

        if (!projection.TryValidateVertices(geometry, uv, stream, (int)preparation.Groups))
        {
            reason = "meshlet vertex projection invalid or non-finite";

            return false;
        }

        if (!projection.TryWriteHostConstants(stream, (int)preparation.Groups, snapshot))
        {
            reason = "host projection constants invalid";

            return false;
        }

        snapshot[MeshStencilProjection.HostConstantBytes..MeshStencilUploadLayout.ConstantsAllocation].Clear();

        var materialCount = BinaryPrimitives.ReadUInt32LittleEndian(constants);

        if (preparation.ColorTargets != null &&
            !TryWriteMeshColorProbeConstants(materials, materialCount, snapshot, out reason))
        {
            return false;
        }

        // Detect descriptor/header changes during preparation; this is not a substitute
        // for guest synchronization or a complete physical-alias coherence model.
        Span<byte> recheckConstants = stackalloc byte[MeshStencilProjection.ConstantBytes];
        Span<byte> recheckHeader = stackalloc byte[MeshVertexStreams.HeaderBytes];

        if (!TryReadMeshStencilBindings(preparation.Table, preparation.NativeBindings, out var recheck) ||
            recheck != bindings || !TryReadGuestMemory(bindings.ConstantsAddress, recheckConstants) ||
            !constants.SequenceEqual(recheckConstants) || !TryReadGuestMemory(root, recheckHeader) ||
            !header.SequenceEqual(recheckHeader))
        {
            reason = "binding or vertex header/constant metadata changed during snapshot";

            return false;
        }

        // Zero unused capacity on each submission, including final raw SRV word padding.
        snapshot.Slice(MeshStencilUploadLayout.ConstantsAllocation + geometry.Length,
            layout.GeometryBytes - geometry.Length).Clear();
        snapshot.Slice(layout.UvOffset + uv.Length, layout.UvBytes - uv.Length).Clear();

        return true;
    }

    private static bool TryReadMeshStencilBindings(ulong table, MeshNativeBindingPlan nativeBindings,
        out MeshStencilBindings bindings)
    {
        bindings = default;
        var lastOffset = Math.Max(Math.Max(nativeBindings.MaterialOffset, nativeBindings.GeometryOffset),
            Math.Max(nativeBindings.TextureOffset, nativeBindings.ConstantOffset));

        if (table == 0 || table > ulong.MaxValue - lastOffset - 32 ||
            !TryDescribeMeshPlacedBuffer(table + nativeBindings.MaterialOffset, false, out var materials) ||
            !TryDescribeMeshPlacedBuffer(table + nativeBindings.GeometryOffset, true, out var geometry) ||
            !TryReadMappingRecord(table + nativeBindings.ConstantOffset, out ConstantDescriptor constant) ||
            constant.Tag != ConstantTag || constant.Size != MeshStencilProjection.ConstantBytes)
        {
            return false;
        }

        bindings = new MeshStencilBindings(materials, geometry, constant.Address);

        return true;
    }

    private static bool TryDescribeMeshPlacedBuffer(ulong handle, bool raw, out MeshGuestBuffer buffer)
    {
        buffer = default;

        if (!TryReadMappingRecord(handle, out DescriptorToken token) || token.Tag != DescriptorTag || token.Kind != 70)
        {
            return false;
        }

        DescriptorMetadata? metadata;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(token.Id, out metadata);
        }

        if (metadata == null || metadata.Kind != 70 || metadata.Extra is not { Length: 56 } extra ||
            metadata.Description is not { Length: 64 } view || sizeof(ResourceDescription) != 56)
        {
            return false;
        }

        var desc = MemoryMarshal.Read<ResourceDescription>(extra);
        var address = BinaryPrimitives.ReadUInt64LittleEndian(view.AsSpan(40));
        var stride = raw ? 4UL : 304UL;

        if (desc.Dimension != 1 || desc.Width is 0 or > MeshInputLimit || address == 0 ||
            address > (ulong)nint.MaxValue || desc.Width > (ulong)nint.MaxValue - address ||
            ReadMeshWord(view, 0) != (raw ? 39U : 0U) || ReadMeshWord(view, 4) != 1 ||
            BinaryPrimitives.ReadUInt64LittleEndian(view.AsSpan(16)) != 0 ||
            ReadMeshWord(view, 28) != (raw ? 0U : 304U) || ReadMeshWord(view, 32) != (raw ? 1U : 0U) ||
            ReadMeshWord(view, 24) * stride != desc.Width)
        {
            return false;
        }

        buffer = new MeshGuestBuffer(address, (int)desc.Width);

        return true;
    }

    private static uint ReadMeshWord(ReadOnlySpan<byte> bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
    }

    private static bool RejectMeshStencil(string reason)
    {
        Console.Error.WriteLine($"[graphics] IRX-MESH-R5 refused: {reason}.");

        return false;
    }

    private static bool TryWriteMeshColorProbeConstants(ReadOnlySpan<byte> materials, uint materialCount,
        Span<byte> snapshot, out string? reason)
    {
        const int MaterialBytes = 304;
        const int PaletteOffset = 0x64;
        const int OpacityOffset = 0xAC;
        reason = null;

        if (materialCount == 0 || (ulong)materialCount * MaterialBytes > (ulong)materials.Length ||
            snapshot.Length < MeshStencilProjection.HostConstantBytes + 16)
        {
            reason = $"diagnostic palette material range invalid: count={materialCount}; bytes={materials.Length}";

            return false;
        }

        // Diagnostic approximation only. A one-material draw must not read a second
        // record. The prior two-layer approximation remains unchanged for count >= 2.
        var first = ReadMeshWord(materials, PaletteOffset);
        var second = first;
        var weight = 0.0f;

        if (materialCount >= 2)
        {
            second = ReadMeshWord(materials, MaterialBytes + PaletteOffset);
            weight = BinaryPrimitives.ReadSingleLittleEndian(materials[(MaterialBytes + OpacityOffset)..]);

            if (!float.IsFinite(weight) || weight < 0.0f || weight > 1.0f)
            {
                reason = $"diagnostic second material opacity outside verified range: {weight:R}";

                return false;
            }
        }

        var color = snapshot.Slice(MeshStencilProjection.HostConstantBytes, 16);

        for (var component = 0; component < 3; component++)
        {
            var shift = component * 8;
            var a = ((first >> shift) & 255U) / 255.0f;
            var b = ((second >> shift) & 255U) / 255.0f;
            BinaryPrimitives.WriteSingleLittleEndian(color[(component * sizeof(float))..], a + (b - a) * weight);
        }

        BinaryPrimitives.WriteSingleLittleEndian(color[12..], 1.0f);

        return true;
    }

    private static bool IsMeshColorProbeState(GraphicsPipelineMetadata metadata)
    {
        if (metadata.State.Count != 8 || metadata.State.Select(static record => record.Kind).Distinct().Count() != 8)
        {
            return false;
        }

        foreach (var record in metadata.State)
        {
            if (record.Kind == 21)
            {
                var bytes = record.Bytes;

                if (bytes.Length != 64 || ReadMeshWord(bytes, 0) != 21 || ReadMeshWord(bytes, 4) != 0 ||
                    ReadMeshWord(bytes, 8) != 0 || ReadMeshWord(bytes, 12) != 8 || ReadMeshWord(bytes, 16) != 0 ||
                    bytes[20] != 255 || bytes[21] != 0 || ReadMeshWord(bytes, 56) != 0)
                {
                    return false;
                }

                for (var face = 24; face <= 40; face += 16)
                {
                    if (ReadMeshWord(bytes, face) != 1 || ReadMeshWord(bytes, face + 4) != 1 ||
                        ReadMeshWord(bytes, face + 8) != 1 || ReadMeshWord(bytes, face + 12) != 8)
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
                _ => null
            };

            if (!PipelineStateIdentity.Matches(record.Kind, record.Bytes, expected))
            {
                return RejectMeshStencil($"color PSO kind={record.Kind}; expected={expected}; " +
                                         $"canonical={PipelineStateIdentity.CanonicalHash(record.Kind, record.Bytes)}");
            }
        }

        return true;
    }

    private static bool IsMeshStencilState(GraphicsPipelineMetadata metadata, out byte writeMask)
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
                _ => null
            };

            if (record.Kind == 21)
            {
                if (!MeshStencilStateContract.TryReadWriteMask(record.Bytes, out admittedMask))
                {
                    return RejectMeshStencil(
                        "stencil state requires disabled depth, always/replace and a single write bit");
                }
            }
            else if (!PipelineStateIdentity.Matches(record.Kind, record.Bytes, expected))
            {
                return RejectMeshStencil($"stencil PSO kind={record.Kind}; expected={expected}; " +
                                         $"canonical={PipelineStateIdentity.CanonicalHash(record.Kind, record.Bytes)}");
            }
        }

        const uint required = (1U << 8) | (1U << 9) | (1U << 10) | (1U << 14) |
                              (1U << 15) | (1U << 16) | (1U << 17) | (1U << 21);

        if (seen != required || admittedMask == 0)
        {
            return false;
        }

        writeMask = admittedMask;

        return true;
    }

    private static void WriteMeshRawSrv(ID3D12Resource* resource, D3D12_CPU_DESCRIPTOR_HANDLE cpu, int offset,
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

        _host->CreateShaderResourceView(resource, &view, cpu);
    }

    private static (nint Root, nint Pipeline) CreateMeshStencilPipeline(bool colorPass, byte writeMask)
    {
        if (colorPass ? writeMask != 0 : !MeshStencilStateContract.TryGetPipelineIndex(writeMask, out _))
        {
            return default;
        }

        var path = Environment.GetEnvironmentVariable("IRX_MESH_STENCIL_DXIL");

        if (_host == null || string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            RejectMeshStencil("IRX_MESH_STENCIL_DXIL must identify the locally compiled R4 shader");

            return default;
        }

        var options = new D3D12_FEATURE_DATA_D3D12_OPTIONS7();
        var capability = (int)_host->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_D3D12_OPTIONS7, &options,
            (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS7));

        if (capability < 0 || (uint)options.MeshShaderTier == 0)
        {
            RejectMeshStencil($"mesh shader tier unsupported: 0x{capability:X8}");

            return default;
        }

        Console.Error.WriteLine($"[graphics] IRX-MESH-R5 mesh shader tier={(uint)options.MeshShaderTier}.");
        byte[] shader;

        try
        {
            var info = new FileInfo(path);

            if (info.Length is < 32 or > MeshInputLimit)
            {
                return default;
            }

            shader = File.ReadAllBytes(path);
        }
        catch (IOException exception)
        {
            RejectMeshStencil(exception.Message);

            return default;
        }
        catch (UnauthorizedAccessException exception)
        {
            RejectMeshStencil(exception.Message);

            return default;
        }

        if (shader.Length is < 32 or > MeshInputLimit || !shader.AsSpan(0, 4).SequenceEqual("DXBC"u8))
        {
            return default;
        }

        byte[]? pixelShader = null;

        if (colorPass)
        {
            var pixelPath = Environment.GetEnvironmentVariable("IRX_MESH_COLOR_DXIL");

            try
            {
                if (string.IsNullOrWhiteSpace(pixelPath) || !File.Exists(pixelPath) ||
                    new FileInfo(pixelPath).Length is < 32 or > MeshInputLimit)
                {
                    RejectMeshStencil("IRX_MESH_COLOR_DXIL must identify the compiled diagnostic pixel shader");

                    return default;
                }

                pixelShader = File.ReadAllBytes(pixelPath);

                if (pixelShader.Length is < 32 or > MeshInputLimit || !pixelShader.AsSpan(0, 4).SequenceEqual("DXBC"u8))
                {
                    return default;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                RejectMeshStencil(exception.Message);

                return default;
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
            var hr = SerializeWorkbenchRoot(&signature, &blob, &errors);

            if (hr < 0 || blob == 0)
            {
                RejectMeshStencil($"root serialization 0x{hr:X8}");

                return default;
            }

            var rootBytes = ReadShaderBlob(blob, MaximumRootSignatureBytes);
            var rootId = RootSignatureId;

            fixed (byte* p = rootBytes)
            {
                hr = CreateWorkbenchRootSignature(0, p, (nuint)rootBytes.Length, &rootId, &root);
            }

            if (hr < 0 || root == null)
            {
                RejectMeshStencil($"root creation 0x{hr:X8}");

                return default;
            }

            var device2Id = new Guid("30baa41e-b15b-475c-a0bb-1af5c5b64328");
            hr = _host->QueryInterface(&device2Id, &device2);

            if (hr < 0 || device2 == null)
            {
                RejectMeshStencil($"ID3D12Device2 0x{hr:X8}");

                return default;
            }

            var streamWords = stackalloc ulong[MeshPsoCapacity / sizeof(ulong)];
            var stream = (byte*)streamWords;
            new Span<byte>(stream, MeshPsoCapacity).Clear();
            var length = 0;
            var face = new D3D12_DEPTH_STENCILOP_DESC
            {
                StencilFailOp = (D3D12_STENCIL_OP)1, StencilDepthFailOp = (D3D12_STENCIL_OP)1,
                StencilPassOp = (D3D12_STENCIL_OP)(colorPass ? 1 : 3), StencilFunc = (D3D12_COMPARISON_FUNC)8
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
                        formats.RTFormats[slot] = (DXGI_FORMAT)(slot == 0 ? 29 : 28);
                    }

                    blend.RenderTarget[slot] = new D3D12_RENDER_TARGET_BLEND_DESC
                    {
                        SrcBlend = (D3D12_BLEND)2, DestBlend = (D3D12_BLEND)1,
                        BlendOp = (D3D12_BLEND_OP)1, SrcBlendAlpha = (D3D12_BLEND)2,
                        DestBlendAlpha = (D3D12_BLEND)1, BlendOpAlpha = (D3D12_BLEND_OP)1,
                        LogicOp = (D3D12_LOGIC_OP)4, RenderTargetWriteMask = (byte)(slot == 0 ? 15 : 0)
                    };
                }
            }

            fixed (byte* code = shader)
            fixed (byte* pixel = pixelShader)
            {
                // D3D12 stream subobjects begin at pointer alignment; pointer-bearing payloads
                // start at +8, fixed-function payloads at +4. No IA layout.
                AppendMeshPso(stream, ref length, 0, (nint)root, 8);
                AppendMeshPso(stream, ref length, 25, new D3D12_SHADER_BYTECODE
                {
                    pShaderBytecode = code, BytecodeLength = (nuint)shader.Length
                }, 8);

                if (colorPass)
                {
                    AppendMeshPso(stream, ref length, 2, new D3D12_SHADER_BYTECODE
                    {
                        pShaderBytecode = pixel, BytecodeLength = (nuint)pixelShader!.Length
                    }, 8);
                    AppendMeshPso(stream, ref length, 8, blend);
                }

                AppendMeshPso(stream, ref length, 9, uint.MaxValue);
                AppendMeshPso(stream, ref length, 10, raster);
                AppendMeshPso(stream, ref length, 14, 3U);
                AppendMeshPso(stream, ref length, 15, formats);
                AppendMeshPso(stream, ref length, 16, colorPass ? 0U : 20U);
                AppendMeshPso(stream, ref length, 17, new DXGI_SAMPLE_DESC { Count = 1 });
                AppendMeshPso(stream, ref length, 21, depth);
                var desc = new D3D12_PIPELINE_STATE_STREAM_DESC
                {
                    SizeInBytes = (nuint)length, pPipelineStateSubobjectStream = stream
                };
                var id = PipelineId;
                hr = CreateWorkbenchStreamPipeline((ID3D12Device2*)device2, &desc, &id, &pipeline);
            }

            Console.Error.WriteLine($"[graphics] IRX-MESH-R5 host PSO: HRESULT=0x{hr:X8}; created={pipeline != null}; "
                                    +
                                    $"color={colorPass}; stencilWriteMask=0x{writeMask:X2}.");

            if (hr < 0 || pipeline == null)
            {
                return default;
            }

            var result = ((nint)root, (nint)pipeline);
            root = pipeline = null;

            return result;
        }
        finally
        {
            ReleaseHostObject((nint)pipeline);
            ReleaseHostObject((nint)device2);
            ReleaseHostObject((nint)root);
            ReleaseHostObject(errors);
            ReleaseHostObject(blob);
        }
    }

    private static void AppendMeshPso<T>(byte* stream, ref int length, uint kind, T payload, int offset = 4)
        where T : unmanaged
    {
        var bytes = (offset + sizeof(T) + 7) & ~7;

        if (length > MeshPsoCapacity - bytes)
        {
            Environment.FailFast("[graphics] Mesh pipeline stream budget exceeded.");
        }

        Unsafe.WriteUnaligned(stream + length, kind);
        Unsafe.WriteUnaligned(stream + length + offset, payload);
        length += bytes;
    }
}
