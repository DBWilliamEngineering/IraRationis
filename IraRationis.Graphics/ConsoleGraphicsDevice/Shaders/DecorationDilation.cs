// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Security.Cryptography;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Compute;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const string DecorationDilationContainerHash =
        "51F7DB041DDDC66A4428A09207D44F93D16C8A13D8FBA1A96FBD104916E075FE";
    private static readonly Lazy<(nint Root, nint Pipeline)> DecorationDilationPipeline =
        new(CreateDecorationDilationPipeline);

    private static bool RejectDecorationDilation(string reason)
    {
        Console.Error.WriteLine($"[graphics] IRX-GFX-COMPUTE-R22: REFUSED dilation: {reason}.");

        return false;
    }

    private static bool TryRecordDecorationDilation(nint self, RecordedCommandState state,
        ComputePipelineState metadata,
        uint x, uint y, uint z, uint flags)
    {
        if (_host == null || Host(self) == 0 || !CanExecuteDirectCompute(self) || flags != 0 ||
            z != 1 || x is 0 or > 2048 || y is 0 or > 2048 ||
            state.Compute.Signature != metadata.Root || !IsRootSignature(metadata.Root) ||
            state.Compute.Tables.Count != 2 || !state.Compute.Tables.ContainsKey(0) ||
            !state.Compute.Tables.TryGetValue(1, out var table) || table == 0 ||
            table > (ulong)nint.MaxValue - 96 || state.Compute.Constants.Count != 0 || state.Compute.Views.Count != 0 ||
            state.MemoryBoundaries.Count >= MaximumMemoryOperations)
        {
            return RejectDecorationDilation("dispatch, root bindings or boundary budget");
        }

        var root = RootSignatureBlob(metadata.Root);

        if (root.Length != 7600 || Convert.ToHexString(SHA256.HashData(root)) != DecorationCopyRootHash)
        {
            return RejectDecorationDilation("root signature identity");
        }

        if (!TryGetTextureSource(state, table, out var stencil) || stencil is not { Kind: 18 } ||
            stencil.Description is not { Length: 40 } stencilView ||
            !TryReadMappingRecord(table + 32, out DescriptorToken token) || token.Tag != DescriptorTag
            || token.Kind != 19 ||
            !TryReadConstantDescriptor(table + 64, StencilMaskedDilationCompiler.GuestConstantBytes, out var constants)
            ||
            constants.Size != StencilMaskedDilationCompiler.GuestConstantBytes)
        {
            return RejectDecorationDilation("stencil SRV, color UAV or exact CBV binding");
        }

        DescriptorMetadata? record;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(token.Id, out record);
        }

        if (record is not { Kind: 19, Description: { Length: 40 } uav } || record.Counter != 0 ||
            !IsResource(record.Resource) || record.Resource == stencil.Resource)
        {
            return RejectDecorationDilation("color UAV metadata, counter or resource identity");
        }

        var depth = (ResourceObject*)stencil.Resource;
        var color = (ResourceObject*)record.Resource;
        var mip = ReadDescriptorUInt32(uav, 8);

        if (color->Generation != record.ResourceGeneration || depth->Generation != stencil.Generation ||
            !StencilPlaneViewPolicy.TryResolve(depth->Description, stencilView, out _) ||
            !IsIdentityCopySurface(color->Description) || (color->Description.Flags & 4U) == 0 ||
            HostTextureViewFormats.BackingFormat(color->Description) is not (27 or 28) ||
            ReadDescriptorUInt32(uav, 0) != 28 || ReadDescriptorUInt32(uav, 4) != 4 ||
            ReadDescriptorUInt32(uav, 12) != 0 || mip >= color->Description.MipLevels)
        {
            return RejectDecorationDilation("stencil plane or linear RGBA8 UAV view contract");
        }

        var width = Math.Max(1UL, color->Description.Width >> (int)mip);
        var height = Math.Max(1U, color->Description.Height >> (int)mip);

        if (width != depth->Description.Width || height != depth->Description.Height || width != height ||
            (ulong)x * StencilMaskedDilationCompiler.ThreadsPerAxis != width ||
            (ulong)y * StencilMaskedDilationCompiler.ThreadsPerAxis != height ||
            depth->Address == 0 || color->Address == 0 ||
            !ResourceFootprint(depth->Description, out var depthFootprint) ||
            !ResourceFootprint(color->Description, out var colorFootprint) ||
            depthFootprint.Size > ulong.MaxValue - depth->Address
            || colorFootprint.Size > ulong.MaxValue - color->Address ||
            (depth->Address < color->Address + colorFootprint.Size
             && color->Address < depth->Address + depthFootprint.Size))
        {
            return RejectDecorationDilation("selected extent or virtual backing overlap");
        }

        if (!TryProveTextureTransferBacking(depth, color, out var backing, out var reason))
        {
            return RejectDecorationDilation($"physical backing: {reason}");
        }

        var output = new TextureSource(table + 32, token.Id, token.Kind, record.Resource,
            record.ResourceGeneration, record.Description);
        state.RetainObject(stencil.Resource);
        state.RetainObject(output.Resource);
        var boundary = new DecorationDilationBoundary(stencil, output, table + 64, x, y, z, mip, backing);
        SealMemoryBoundary(self, state, null, null, new DeferredCopy(0, 0, 0, Dilation: boundary));
        Console.Error.WriteLine(
            $"[graphics] IRX-GFX-COMPUTE-R22: RECORDED dilation {width}x{height}; mip={mip}; backing={reason}.");

        return true;
    }

    private static void ExecuteDecorationDilation(nint queue, DecorationDilationBoundary boundary)
    {
        if (queue == 0 || !IsTextureSourceCurrent(boundary.Stencil) || !IsTextureSourceCurrent(boundary.Color))
        {
            Environment.FailFast("[graphics] R22 dilation descriptors or generations changed before submission.");
        }

        var depth = (ResourceObject*)boundary.Stencil.Resource;
        var color = (ResourceObject*)boundary.Color.Resource;

        if (boundary.BackingProof is { } proof && !IsTextureTransferBackingCurrent(depth, color, proof))
        {
            Environment.FailFast("[graphics] R22 dilation physical mapping changed before submission.");
        }

        if (!TryReadConstantDescriptor(boundary.ConstantHandle, StencilMaskedDilationCompiler.GuestConstantBytes,
                out var constants) || constants.Size != StencilMaskedDilationCompiler.GuestConstantBytes)
        {
            RefuseUnavailableProducer("DecorationDilation", "R22 dilation CBV unavailable at submission.");

            return;
        }

        Span<byte> guest = stackalloc byte[StencilMaskedDilationCompiler.GuestConstantBytes];
        guest.Clear();
        var width = checked((uint)Math.Max(1UL, color->Description.Width >> (int)boundary.Mip));
        var height = Math.Max(1U, color->Description.Height >> (int)boundary.Mip);

        if (!TryReadGuestMemory(constants.Address, guest) ||
            !TryReadConstantDescriptor(boundary.ConstantHandle, guest.Length, out var current) ||
            !MatchesConstantDescriptor(constants, current) ||
            !StencilMaskedDilationCompiler.TryReadParameters(guest, width, height,
                boundary.GroupsX, boundary.GroupsY, boundary.GroupsZ, out var extent, out var bit))
        {
            RefuseUnavailableProducer("DecorationDilation", $"R22 dilation parameter contract failed: extent={width}x{height}; " +
                                      $"bound={BinaryPrimitives.ReadUInt32LittleEndian(guest[0x10..])}; bit={BinaryPrimitives.ReadUInt32LittleEndian(guest[0x74..])}.");

            return;
        }

        var stencilReady = TryReadDecorationProducer(boundary.Stencil.Resource, StencilPlaneViewPolicy.Plane, queue,
            out var stencilDiagnostic);
        var colorReady =
            TryReadDecorationProducer(boundary.Color.Resource, boundary.Mip, queue, out var colorDiagnostic);

        if (depth->HostResource != 0 && depth->HostResource == color->HostResource)
        {
            Environment.FailFast("[graphics] R22 dilation source and destination host resources alias.");
        }

        if (!stencilReady || !colorReady || depth->HostResource == 0 || color->HostResource == 0)
        {
            RefuseUnavailableProducer("DecorationDilation", $"R22 dilation producer coherence refused: stencilReady={stencilReady}; " +
                                      $"colorReady={colorReady}; stencilDiagnostic={stencilDiagnostic}; colorDiagnostic={colorDiagnostic}; " +
                                      $"queue=0x{queue:X}; stencilWriter=0x{GetResourceWriterQueue(boundary.Stencil.Resource):X}; " +
                                      $"colorWriter=0x{GetColorSubresourceWriter(boundary.Color.Resource, boundary.Mip):X}. " +
                                      "IRX_DECORATION_DIAGNOSTICS=1 permits only completed same-queue diagnostic mesh/copy producers.");

            return;
        }

        var diagnostic = stencilDiagnostic || colorDiagnostic;
        var pipeline = DecorationDilationPipeline.Value;
        const uint common = 0;
        const uint shaderRead = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
        const uint unordered = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
        using var utility = AcquireUtilityContext(256, 2);
        Span<byte> parameters = stackalloc byte[256];
        parameters.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(parameters, extent);
        BinaryPrimitives.WriteUInt32LittleEndian(parameters[4..], bit);
        MapPlanarColorUpload(utility.Upload, parameters);

        var heap = (ID3D12DescriptorHeap*)utility.Heap;
        var cpu = heap->GetCPUDescriptorHandleForHeapStart();
        var srv = StencilPlaneViewPolicy.CreateHostView();
        _host->CreateShaderResourceView((ID3D12Resource*)depth->HostResource, &srv, cpu);
        cpu.ptr += _host->GetDescriptorHandleIncrementSize(0);
        var uav = new D3D12_UNORDERED_ACCESS_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
            ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D
        };
        uav.Anonymous.Texture2D.MipSlice = boundary.Mip;
        _host->CreateUnorderedAccessView((ID3D12Resource*)color->HostResource, null, &uav, cpu);
        TransitionHostResource(utility.List, depth->HostResource, common, shaderRead, StencilPlaneViewPolicy.Plane);
        TransitionHostResource(utility.List, color->HostResource, common, unordered, boundary.Mip);
        var commands = (ID3D12GraphicsCommandList*)utility.List;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetComputeRootSignature((ID3D12RootSignature*)pipeline.Root);
        commands->SetPipelineState((ID3D12PipelineState*)pipeline.Pipeline);
        var address = ((ID3D12Resource*)utility.Upload)->GetGPUVirtualAddress();
        commands->SetComputeRootConstantBufferView(0, address);
        commands->SetComputeRootConstantBufferView(1, address);
        commands->SetComputeRootDescriptorTable(2, heap->GetGPUDescriptorHandleForHeapStart());
        commands->Dispatch(boundary.GroupsX, boundary.GroupsY, boundary.GroupsZ);
        TransitionHostResource(utility.List, color->HostResource, unordered, common, boundary.Mip);
        TransitionHostResource(utility.List, depth->HostResource, shaderRead, common, StencilPlaneViewPolicy.Plane);
        utility.SubmitAndWait(queue);

        if (diagnostic)
        {
            MarkDecorationDiagnosticWrite(queue, boundary.Color.Resource, boundary.Mip);
        }
        else if (SupportsColorSubresourceTracking(color->Description))
        {
            MarkSubmittedColorSubresources(queue, new AttachmentWrite(0, boundary.Color.Resource, boundary.Mip,
                1));
        }
        else
        {
            MarkGpuWrite(boundary.Color.Resource, queue);
        }

        Interlocked.Increment(ref _dispatches);
        Console.Error.WriteLine($"[graphics] IRX-GFX-COMPUTE-R22: GPU COMPLETED dilation {extent}x{extent}; " +
                                $"bit={bit}; mip={boundary.Mip}; diagnostic={diagnostic}.");
    }

    private static (nint Root, nint Pipeline) CreateDecorationDilationPipeline()
    {
        var feature = new D3D12_FEATURE_DATA_FORMAT_SUPPORT { Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM };
        var required = D3D12_FORMAT_SUPPORT2.D3D12_FORMAT_SUPPORT2_UAV_TYPED_LOAD |
                       D3D12_FORMAT_SUPPORT2.D3D12_FORMAT_SUPPORT2_UAV_TYPED_STORE;

        if ((int)_host->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_FORMAT_SUPPORT, &feature,
                (uint)sizeof(D3D12_FEATURE_DATA_FORMAT_SUPPORT)) < 0 || (feature.Support2 & required) != required ||
            !SupportsHostTextureAccess(StencilPlaneViewPolicy.Format,
                D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_LOAD))
        {
            throw new NotSupportedException("R22 dilation requires stencil loads and RGBA8 typed UAV load/store.");
        }

        var code = CompileHostShader(StencilMaskedDilationCompiler.HostSource, "cs_5_1", Console.Error)
                   ?? throw new InvalidOperationException("R22 dilation shader compilation failed.");
        var rootBytes = SerializeColorLutRoot()
                        ?? throw new InvalidOperationException("R22 dilation root serialization failed.");
        void* root = null;
        void* pipeline = null;

        try
        {
            var rootId = RootSignatureId;
            var pipelineId = PipelineId;

            fixed (byte* bytes = rootBytes)
            {
                CheckHostResult(CreateWorkbenchRootSignature(0, bytes, (nuint)rootBytes.Length, &rootId, &root),
                    "R22 dilation root");
                RequireHostObject((nint)root, "R22 dilation root");
            }

            fixed (byte* bytes = code)
            {
                var description = new D3D12_COMPUTE_PIPELINE_STATE_DESC
                {
                    pRootSignature = (ID3D12RootSignature*)root,
                    CS = new D3D12_SHADER_BYTECODE { pShaderBytecode = bytes, BytecodeLength = (nuint)code.Length }
                };
                CheckHostResult(CreateWorkbenchComputePipeline(&description, &pipelineId, &pipeline),
                    "R22 dilation PSO");
                RequireHostObject((nint)pipeline, "R22 dilation PSO");
            }

            var result = ((nint)root, (nint)pipeline);
            root = pipeline = null;

            return result;
        }
        finally
        {
            ReleaseHostObject((nint)pipeline);
            ReleaseHostObject((nint)root);
        }
    }
}
