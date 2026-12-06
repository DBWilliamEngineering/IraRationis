// /*
//  * @file DecorationDilation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\DecorationDilation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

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
        new(valueFactory: CreateDecorationDilationPipeline);

    private static bool RejectDecorationDilation(
        string reason)
    {
        Console.Error.WriteLine(value: $"[graphics] IRX-GFX-COMPUTE-R22: REFUSED dilation: {reason}.");

        return false;
    }

    private static bool TryRecordDecorationDilation(
        nint self,
        RecordedCommandState state,
        ComputePipelineState metadata,
        uint x,
        uint y,
        uint z,
        uint flags)
    {
        if (_host == null
            || Host(value: self) == 0
            || !CanExecuteDirectCompute(list: self)
            || flags != 0
            || z != 1
            || x is 0 or > 2048
            || y is 0 or > 2048
            || state.Compute.Signature != metadata.Root
            || !IsRootSignature(value: metadata.Root)
            || state.Compute.Tables.Count != 2
            || !state.Compute.Tables.ContainsKey(key: 0)
            || !state.Compute.Tables.TryGetValue(
                key: 1,
                value: out var table)
            || table == 0
            || table > (ulong)nint.MaxValue - 96
            || state.Compute.Constants.Count != 0
            || state.Compute.Views.Count != 0
            || state.MemoryBoundaries.Count >= MaximumMemoryOperations)
        {
            return RejectDecorationDilation(reason: "dispatch, root bindings or boundary budget");
        }

        var root = RootSignatureBlob(value: metadata.Root);

        if (root.Length != 7600
            || Convert.ToHexString(inArray: SHA256.HashData(source: root)) != DecorationCopyRootHash)
        {
            return RejectDecorationDilation(reason: "root signature identity");
        }

        if (!TryGetTextureSource(
                state: state,
                handle: table,
                source: out var stencil)
            || stencil is not { Kind: 18 }
            || stencil.Description is not { Length: 40 } stencilView
            || !TryReadMappingRecord(
                address: table + 32,
                result: out DescriptorToken token)
            || token.Tag != DescriptorTag
            || token.Kind != 19
            || !TryReadConstantDescriptor(
                address: table + 64,
                minimum: StencilMaskedDilationCompiler.GuestConstantBytes,
                descriptor: out var constants)
            || constants.Size != StencilMaskedDilationCompiler.GuestConstantBytes)
        {
            return RejectDecorationDilation(reason: "stencil SRV, color UAV or exact CBV binding");
        }

        DescriptorMetadata? record;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(
                key: token.Id,
                value: out record);
        }

        if (record is not { Kind: 19, Description: { Length: 40 } uav }
            || record.Counter != 0
            || !IsResource(value: record.Resource)
            || record.Resource == stencil.Resource)
        {
            return RejectDecorationDilation(reason: "color UAV metadata, counter or resource identity");
        }

        var depth = (ResourceObject*)stencil.Resource;
        var color = (ResourceObject*)record.Resource;

        var mip = ReadDescriptorUInt32(
            bytes: uav,
            offset: 8);

        if (color->Generation != record.ResourceGeneration
            || depth->Generation != stencil.Generation
            || !StencilPlaneViewPolicy.TryResolve(
                storage: depth->Description,
                descriptor: stencilView,
                subresource: out var _)
            || !IsIdentityCopySurface(description: color->Description)
            || (color->Description.Flags & 4U) == 0
            || HostTextureViewFormats.BackingFormat(guest: color->Description) is not (27 or 28)
            || ReadDescriptorUInt32(
                bytes: uav,
                offset: 0)
            != 28
            || ReadDescriptorUInt32(
                bytes: uav,
                offset: 4)
            != 4
            || ReadDescriptorUInt32(
                bytes: uav,
                offset: 12)
            != 0
            || mip >= color->Description.MipLevels)
        {
            return RejectDecorationDilation(reason: "stencil plane or linear RGBA8 UAV view contract");
        }

        var width = Math.Max(
            val1: 1UL,
            val2: color->Description.Width >> (int)mip);

        var height = Math.Max(
            val1: 1U,
            val2: color->Description.Height >> (int)mip);

        if (width != depth->Description.Width
            || height != depth->Description.Height
            || width != height
            || (ulong)x * StencilMaskedDilationCompiler.ThreadsPerAxis != width
            || (ulong)y * StencilMaskedDilationCompiler.ThreadsPerAxis != height
            || depth->Address == 0
            || color->Address == 0
            || !ResourceFootprint(
                description: depth->Description,
                info: out var depthFootprint)
            || !ResourceFootprint(
                description: color->Description,
                info: out var colorFootprint)
            || depthFootprint.Size > ulong.MaxValue - depth->Address
            || colorFootprint.Size > ulong.MaxValue - color->Address
            || (depth->Address < color->Address + colorFootprint.Size
                && color->Address < depth->Address + depthFootprint.Size))
        {
            return RejectDecorationDilation(reason: "selected extent or virtual backing overlap");
        }

        if (!TryProveTextureTransferBacking(
                source: depth,
                destination: color,
                proof: out var backing,
                reason: out var reason))
        {
            return RejectDecorationDilation(reason: $"physical backing: {reason}");
        }

        var output = new TextureSource(
            Handle: table + 32,
            Token: token.Id,
            Kind: token.Kind,
            Resource: record.Resource,
            Generation: record.ResourceGeneration,
            Description: record.Description);

        state.RetainObject(value: stencil.Resource);
        state.RetainObject(value: output.Resource);

        var boundary = new DecorationDilationBoundary(
            Stencil: stencil,
            Color: output,
            ConstantHandle: table + 64,
            GroupsX: x,
            GroupsY: y,
            GroupsZ: z,
            Mip: mip,
            BackingProof: backing);

        SealMemoryBoundary(
            self: self,
            state: state,
            write: null,
            wait: null,
            copy: new DeferredCopy(
                Destination: 0,
                Source: 0,
                Size: 0,
                Dilation: boundary));

        Console.Error.WriteLine(
            value: $"[graphics] IRX-GFX-COMPUTE-R22: RECORDED dilation {width}x{height}; mip={mip}; backing={reason}.");

        return true;
    }

    private static void ExecuteDecorationDilation(
        nint queue,
        DecorationDilationBoundary boundary)
    {
        if (queue == 0
            || !IsTextureSourceCurrent(source: boundary.Stencil)
            || !IsTextureSourceCurrent(source: boundary.Color))
        {
            Environment.FailFast(
                message: "[graphics] R22 dilation descriptors or generations changed before submission.");
        }

        var depth = (ResourceObject*)boundary.Stencil.Resource;
        var color = (ResourceObject*)boundary.Color.Resource;

        if (boundary.BackingProof is { } proof
            && !IsTextureTransferBackingCurrent(
                source: depth,
                destination: color,
                proof: proof))
        {
            Environment.FailFast(message: "[graphics] R22 dilation physical mapping changed before submission.");
        }

        if (!TryReadConstantDescriptor(
                address: boundary.ConstantHandle,
                minimum: StencilMaskedDilationCompiler.GuestConstantBytes,
                descriptor: out var constants)
            || constants.Size != StencilMaskedDilationCompiler.GuestConstantBytes)
        {
            RefuseUnavailableProducer(
                family: "DecorationDilation",
                reason: "R22 dilation CBV unavailable at submission.");

            return;
        }

        Span<byte> guest = stackalloc byte[StencilMaskedDilationCompiler.GuestConstantBytes];
        guest.Clear();

        var width = checked((uint)Math.Max(
            val1: 1UL,
            val2: color->Description.Width >> (int)boundary.Mip));

        var height = Math.Max(
            val1: 1U,
            val2: color->Description.Height >> (int)boundary.Mip);

        if (!TryReadGuestMemory(
                address: constants.Address,
                destination: guest)
            || !TryReadConstantDescriptor(
                address: boundary.ConstantHandle,
                minimum: guest.Length,
                descriptor: out var current)
            || !MatchesConstantDescriptor(
                leftDescriptor: constants,
                rightDescriptor: current)
            || !StencilMaskedDilationCompiler.TryReadParameters(
                guestConstants: guest,
                width: width,
                height: height,
                groupsX: boundary.GroupsX,
                groupsY: boundary.GroupsY,
                groupsZ: boundary.GroupsZ,
                extent: out var extent,
                bit: out var bit))
        {
            RefuseUnavailableProducer(
                family: "DecorationDilation",
                reason: $"R22 dilation parameter contract failed: extent={width}x{height}; "
                + $"bound={BinaryPrimitives.ReadUInt32LittleEndian(source: guest[0x10..])}; bit={BinaryPrimitives.ReadUInt32LittleEndian(source: guest[0x74..])}.");

            return;
        }

        var stencilReady = TryReadDecorationProducer(
            resource: boundary.Stencil.Resource,
            subresource: StencilPlaneViewPolicy.Plane,
            queue: queue,
            diagnostic: out var stencilDiagnostic);

        var colorReady =
            TryReadDecorationProducer(
                resource: boundary.Color.Resource,
                subresource: boundary.Mip,
                queue: queue,
                diagnostic: out var colorDiagnostic);

        if (depth->HostResource != 0 && depth->HostResource == color->HostResource)
        {
            Environment.FailFast(message: "[graphics] R22 dilation source and destination host resources alias.");
        }

        if (!stencilReady || !colorReady || depth->HostResource == 0 || color->HostResource == 0)
        {
            RefuseUnavailableProducer(
                family: "DecorationDilation",
                reason: $"R22 dilation producer coherence refused: stencilReady={stencilReady}; "
                + $"colorReady={colorReady}; stencilDiagnostic={stencilDiagnostic}; colorDiagnostic={colorDiagnostic}; "
                + $"queue=0x{queue:X}; stencilWriter=0x{GetResourceWriterQueue(resource: boundary.Stencil.Resource):X}; "
                + $"colorWriter=0x{GetColorSubresourceWriter(value: boundary.Color.Resource, subresource: boundary.Mip):X}. "
                + "IRX_DECORATION_DIAGNOSTICS=1 permits only completed same-queue diagnostic mesh/copy producers.");

            return;
        }

        var diagnostic = stencilDiagnostic || colorDiagnostic;
        var pipeline = DecorationDilationPipeline.Value;
        const uint common = 0;
        const uint shaderRead = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
        const uint unordered = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS;

        using var utility = AcquireUtilityContext(
            uploadBytes: 256,
            descriptorCount: 2);

        Span<byte> parameters = stackalloc byte[256];
        parameters.Clear();

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: parameters,
            value: extent);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: parameters[4..],
            value: bit);

        MapPlanarColorUpload(
            host: utility.Upload,
            snapshot: parameters);

        var heap = (ID3D12DescriptorHeap*)utility.Heap;
        var cpu = heap->GetCPUDescriptorHandleForHeapStart();
        var srv = StencilPlaneViewPolicy.CreateHostView();

        _host->CreateShaderResourceView(
            pResource: (ID3D12Resource*)depth->HostResource,
            pDesc: &srv,
            DestDescriptor: cpu);

        cpu.ptr += _host->GetDescriptorHandleIncrementSize(DescriptorHeapType: 0);

        var uav = new D3D12_UNORDERED_ACCESS_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
            ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D
        };

        uav.Anonymous.Texture2D.MipSlice = boundary.Mip;

        _host->CreateUnorderedAccessView(
            pResource: (ID3D12Resource*)color->HostResource,
            pCounterResource: null,
            pDesc: &uav,
            DestDescriptor: cpu);

        TransitionHostResource(
            list: utility.List,
            resource: depth->HostResource,
            before: common,
            after: shaderRead,
            subresource: StencilPlaneViewPolicy.Plane);

        TransitionHostResource(
            list: utility.List,
            resource: color->HostResource,
            before: common,
            after: unordered,
            subresource: boundary.Mip);

        var commands = (ID3D12GraphicsCommandList*)utility.List;

        commands->SetDescriptorHeaps(
            NumDescriptorHeaps: 1,
            ppDescriptorHeaps: &heap);

        commands->SetComputeRootSignature(pRootSignature: (ID3D12RootSignature*)pipeline.Root);
        commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)pipeline.Pipeline);
        var address = ((ID3D12Resource*)utility.Upload)->GetGPUVirtualAddress();

        commands->SetComputeRootConstantBufferView(
            RootParameterIndex: 0,
            BufferLocation: address);

        commands->SetComputeRootConstantBufferView(
            RootParameterIndex: 1,
            BufferLocation: address);

        commands->SetComputeRootDescriptorTable(
            RootParameterIndex: 2,
            BaseDescriptor: heap->GetGPUDescriptorHandleForHeapStart());

        commands->Dispatch(
            ThreadGroupCountX: boundary.GroupsX,
            ThreadGroupCountY: boundary.GroupsY,
            ThreadGroupCountZ: boundary.GroupsZ);

        TransitionHostResource(
            list: utility.List,
            resource: color->HostResource,
            before: unordered,
            after: common,
            subresource: boundary.Mip);

        TransitionHostResource(
            list: utility.List,
            resource: depth->HostResource,
            before: shaderRead,
            after: common,
            subresource: StencilPlaneViewPolicy.Plane);

        utility.SubmitAndWait(queue: queue);

        if (diagnostic)
        {
            MarkDecorationDiagnosticWrite(
                queue: queue,
                resource: boundary.Color.Resource,
                subresource: boundary.Mip);
        }
        else if (SupportsColorSubresourceTracking(resource: color->Description))
        {
            MarkSubmittedColorSubresources(
                queue: queue,
                write: new AttachmentWrite(
                    SegmentIndex: 0,
                    Resource: boundary.Color.Resource,
                    FirstSubresource: boundary.Mip,
                    SubresourceCount: 1));
        }
        else
        {
            MarkGpuWrite(
                resource: boundary.Color.Resource,
                queue: queue);
        }

        Interlocked.Increment(location: ref _dispatches);

        Console.Error.WriteLine(
            value: $"[graphics] IRX-GFX-COMPUTE-R22: GPU COMPLETED dilation {extent}x{extent}; "
            + $"bit={bit}; mip={boundary.Mip}; diagnostic={diagnostic}.");
    }

    private static (nint Root, nint Pipeline) CreateDecorationDilationPipeline()
    {
        var feature = new D3D12_FEATURE_DATA_FORMAT_SUPPORT { Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM };

        var required = D3D12_FORMAT_SUPPORT2.D3D12_FORMAT_SUPPORT2_UAV_TYPED_LOAD
            | D3D12_FORMAT_SUPPORT2.D3D12_FORMAT_SUPPORT2_UAV_TYPED_STORE;

        if ((int)_host->CheckFeatureSupport(
                Feature: D3D12_FEATURE.D3D12_FEATURE_FORMAT_SUPPORT,
                pFeatureSupportData: &feature,
                FeatureSupportDataSize: (uint)sizeof(D3D12_FEATURE_DATA_FORMAT_SUPPORT))
            < 0
            || (feature.Support2 & required) != required
            || !SupportsHostTextureAccess(
                format: StencilPlaneViewPolicy.Format,
                requiredSupport: D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_LOAD))
        {
            throw new NotSupportedException(
                message: "R22 dilation requires stencil loads and RGBA8 typed UAV load/store.");
        }

        var code = CompileHostShader(
                source: StencilMaskedDilationCompiler.HostSource,
                profile: "cs_5_1",
                report: Console.Error)
            ?? throw new InvalidOperationException(message: "R22 dilation shader compilation failed.");

        var rootBytes = SerializeColorLutRoot()
            ?? throw new InvalidOperationException(message: "R22 dilation root serialization failed.");

        void* root = null;
        void* pipeline = null;

        try
        {
            var rootId = RootSignatureId;
            var pipelineId = PipelineId;

            fixed (byte* bytes = rootBytes)
            {
                CheckHostResult(
                    resultCode: CreateWorkbenchRootSignature(
                        nodes: 0,
                        data: bytes,
                        size: (nuint)rootBytes.Length,
                        iid: &rootId,
                        root: &root),
                    operation: "R22 dilation root");

                RequireHostObject(
                    value: (nint)root,
                    name: "R22 dilation root");
            }

            fixed (byte* bytes = code)
            {
                var description = new D3D12_COMPUTE_PIPELINE_STATE_DESC
                {
                    pRootSignature = (ID3D12RootSignature*)root,
                    CS = new D3D12_SHADER_BYTECODE { pShaderBytecode = bytes, BytecodeLength = (nuint)code.Length }
                };

                CheckHostResult(
                    resultCode: CreateWorkbenchComputePipeline(
                        description: &description,
                        iid: &pipelineId,
                        pipeline: &pipeline),
                    operation: "R22 dilation PSO");

                RequireHostObject(
                    value: (nint)pipeline,
                    name: "R22 dilation PSO");
            }

            var result = ((nint)root, (nint)pipeline);
            root = pipeline = null;

            return result;
        }
        finally
        {
            ReleaseHostObject(value: (nint)pipeline);
            ReleaseHostObject(value: (nint)root);
        }
    }
}
