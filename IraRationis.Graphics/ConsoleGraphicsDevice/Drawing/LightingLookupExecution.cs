// /*
//  * @file LightingLookupExecution.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\LightingLookupExecution.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file LightingLookupExecution.cs
 * @description Records and submits validated procedural lighting lookup draws.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Raster;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const uint MaximumLightingLookupExtent = 256;

    private const uint LightingLookupRgba = (uint)DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT;

    private const uint LightingLookupRgb = HostTextureViewFormats.Rgb11Float;

    private const uint LightingLookupRgUnorm = (uint)DXGI_FORMAT.DXGI_FORMAT_R16G16_UNORM;

    private const uint LightingLookupRg = (uint)DXGI_FORMAT.DXGI_FORMAT_R16G16_FLOAT;

    private const uint LightingLookupVertexTable = 1;

    private const uint LightingLookupPlacedSrv = 70;

    private const int LightingLookupBufferBytes = 288;

    private static readonly Lock LightingLookupPipelineGate = new();

    private static readonly Dictionary<(string Shader, uint Format), (nint Root, nint Pipeline)>
        LightingLookupPipelines = new();

    private static bool TryRecordLightingLookup(
        nint self,
        RecordedCommandState state,
        uint vertices,
        uint instances,
        uint first,
        uint firstInstance)
    {
        GraphicsPipelineMetadata? metadata;

        lock (PipelineGate)
        {
            _ = GraphicsPipelines.TryGetValue(
                key: state.Pipeline,
                value: out metadata);
        }

        if (metadata is null
            || metadata.Shaders.Count != 2
            || !metadata.Shaders.Any(
                predicate: static shader =>
                    shader.Stage == 1 && shader.Hash == LightingLookupCompiler.VertexHash)
            || metadata.Shaders.Find(match: static shader => shader.Stage == 2) is not { } pixel)
        {
            return false;
        }

        var program = LightingLookupCompiler.FindPixelProgram(hash: pixel.Hash);
        var diagnostic = program is null;

        if (diagnostic)
        {
            if (Environment.GetEnvironmentVariable(variable: "IRX_ENABLE_EXPERIMENTAL_NATIVE_PIXEL_EXECUTION") != "1"
                || Environment.GetEnvironmentVariable(variable: "IRX_ENABLE_EXPERIMENTAL_NATIVE_PIXEL_LOWERING") != "1")
            {
                return RejectLightingLookup(
                    reason: "native pixel lowering/execution opt-ins absent; " + $"pixel={pixel.Hash}");
            }

            program = NativeStraightLinePixelCompiler.FindOrTranslate(
                identity: pixel.Hash,
                containerBytes: pixel.Container.Bytes);

            if (program is null)
            {
                return RejectLightingLookup(
                    reason: $"native pixel interface or instruction contract refused; pixel={pixel.Hash}");
            }
        }

        // Nullability is checked independently of the diagnostic flag.
        if (program is null)
        {
            return false;
        }

        if (!TryGetLightingLookupFormat(
                metadata: metadata,
                program: program,
                format: out var format))
        {
            return RejectLightingLookup(reason: $"{program.Name} unsupported or ambiguous render target format");
        }

        if (!HasLightingLookupState(
                metadata: metadata,
                format: format))
        {
            return RejectLightingLookup(
                reason: $"{program.Name} fixed-function state incompatible with {(DXGI_FORMAT)format}");
        }

        if (_host == null
            || Host(value: self) == 0
            || *(uint*)(self + 0x10) != 0
            || !metadata.IsStream
            || !metadata.CompleteStream
            || metadata.InputLayout is { Length: > 0 }
            || metadata.Root == 0
            || metadata.Root != state.Graphics.Signature
            || !IsRootSignature(value: metadata.Root)
            || Convert.ToHexString(inArray: SHA256.HashData(source: RootSignatureBlob(value: metadata.Root)))
            != LightingLookupCompiler.RootHash
            || state.Topology != (uint)D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST
            || vertices != 3
            || instances != 1
            || first != 0
            || firstInstance != 0
            || state.Vertices.Count != 0
            || state.Targets.Length != 1
            || state.Depth.HasValue
            || state.Viewports is not [var viewport]
            || state.Scissors is not [var scissor]
            || !HasLightingLookupCoverage(
                viewport: viewport,
                scissor: scissor)
            || state.MemoryBoundaries.Count >= MaximumMemoryOperations
            || state.HostViews.Count >= MaximumCommandHostViews
            || state.Graphics.Tables.Count != 2
            || !state.Graphics.Tables.TryGetValue(
                key: LightingLookupVertexTable,
                value: out var descriptor)
            || !TryReadLightingLookupVertexDescriptor(
                handle: descriptor,
                verifyReadable: false))
        {
            return RejectLightingLookup(reason: $"{program.Name} pipeline, coverage, or raw vertex descriptor differs");
        }

        Span<ColorPassAttachment> targets = stackalloc ColorPassAttachment[1];
        ReadOnlySpan<DXGI_FORMAT> formats = [(DXGI_FORMAT)format];

        if (!TryResolveColorPassAttachments(
                list: self,
                handles: state.Targets,
                formats: formats,
                width: (uint)viewport.Width,
                height: (uint)viewport.Height,
                excludedSource: 0,
                excludedDepth: 0,
                attachments: targets,
                allowMipViews: true)
            || !targets[index: 0].CoversResource
            || targets[index: 0].Subresource != 0
            || targets[index: 0].Resource == 0)
        {
            return RejectLightingLookup(reason: $"{program.Name} complete {(DXGI_FORMAT)format} target unavailable");
        }

        var target = (ResourceObject*)targets[index: 0].Resource;

        if (target->Description is not { MipLevels: 1, DepthOrArraySize: 1 }
            || target->Description.Format != format
            || (target->Description.Flags & 7U) != 1U
            || target->Address == 0)
        {
            return RejectLightingLookup(reason: "target resource shape or flags differ");
        }

        var pipeline = GetLightingLookupPipeline(
            metadata: metadata,
            program: program,
            format: format);

        if (pipeline.Root == 0 || pipeline.Pipeline == 0)
        {
            return RejectLightingLookup(reason: "host shader or pipeline creation failed");
        }

        state.RetainObject(value: targets[index: 0].Resource);

        var draw = new LightingLookupDraw(
            Target: targets[index: 0],
            VertexDescriptor: descriptor,
            Viewport: viewport,
            Scissor: scissor,
            Root: pipeline.Root,
            Pipeline: pipeline.Pipeline,
            ProgramName: program.Name,
            Diagnostic: diagnostic);

        SealMemoryBoundary(
            self: self,
            state: state,
            write: null,
            wait: null,
            copy: new DeferredCopy(
                Destination: 0,
                Source: 0,
                Size: 0,
                LightingLookup: draw));

        TraceGraphicsSuccess(
            message: $"[graphics] IRX-LIGHTING-LOOKUP RECORDED: {program.Name}; "
            + $"{viewport.Width}x{viewport.Height}; format={(DXGI_FORMAT)format}; diagnostic={diagnostic}.");

        return true;
    }

    private static bool HasLightingLookupCoverage(
        in D3D12_VIEWPORT viewport,
        in RECT scissor)
    {
        return viewport.TopLeftX == 0
            && viewport.TopLeftY == 0
            && viewport.MinDepth == 0
            && viewport.MaxDepth == 1
            && viewport.Width is >= 1 and <= MaximumLightingLookupExtent
            && viewport.Height is >= 1 and <= MaximumLightingLookupExtent
            && MathF.Truncate(x: viewport.Width) == viewport.Width
            && MathF.Truncate(x: viewport.Height) == viewport.Height
            && scissor.left == 0
            && scissor.top == 0
            && scissor.right == (int)viewport.Width
            && scissor.bottom == (int)viewport.Height;
    }

    private static uint GetLightingLookupFormat(
        LightingLookupProgram program)
    {
        return program.ColorChannels switch
        {
            2 => LightingLookupRgUnorm,
            3 => LightingLookupRgb,
            var _ => LightingLookupRgba
        };
    }

    // The weighted GGX export has two live color terms; its other components
    // are constants. Preserve the previous four-channel contract and admit the
    // captured two-channel storage only for that exact program.
    private static bool SupportsLightingLookupFormat(
        LightingLookupProgram program,
        uint format)
    {
        return format == GetLightingLookupFormat(program: program)
            || (program.Hash == LightingLookupCompiler.WeightedGgxHash && format == LightingLookupRg);
    }

    private static bool TryGetLightingLookupFormat(
        GraphicsPipelineMetadata metadata,
        LightingLookupProgram program,
        out uint format)
    {
        return TryReadSingleColorTargetFormat(
                metadata: metadata,
                format: out format)
            && SupportsLightingLookupFormat(
                program: program,
                format: format);
    }

    private static bool TryReadSingleColorTargetFormat(
        GraphicsPipelineMetadata metadata,
        out uint format)
    {
        const uint renderTargetFormatsKind = 15;
        const int renderTargetRecordBytes = 40;
        const int renderTargetCountOffset = 36;
        const int formatOffset = sizeof(uint);
        format = 0;

        if (metadata.State.Count != 8)
        {
            return false;
        }

        var found = false;

        foreach (var record in metadata.State)
        {
            if (record.Kind != renderTargetFormatsKind)
            {
                continue;
            }

            if (found
                || record.Bytes.Length != renderTargetRecordBytes
                || BinaryPrimitives.ReadUInt32LittleEndian(source: record.Bytes) != renderTargetFormatsKind
                || BinaryPrimitives.ReadUInt32LittleEndian(source: record.Bytes.AsSpan(start: renderTargetCountOffset))
                != 1
                || record
                    .Bytes.AsSpan(
                        start: 2 * sizeof(uint),
                        length: 7 * sizeof(uint))
                    .ContainsAnyExcept(value: (byte)0))
            {
                return false;
            }

            format = BinaryPrimitives.ReadUInt32LittleEndian(source: record.Bytes.AsSpan(start: formatOffset));
            found = true;
        }

        return found;
    }

    private static bool RejectLightingLookup(
        string reason)
    {
        Console.Error.WriteLine(value: $"[graphics] IRX-LIGHTING-LOOKUP refused: {reason}.");

        return false;
    }

    private static bool TryReadLightingLookupVertexDescriptor(
        ulong handle,
        bool verifyReadable)
    {
        if (handle == 0
            || !TryReadMappingRecord(
                address: handle,
                result: out DescriptorToken token)
            || token.Tag != DescriptorTag
            || token.Kind != LightingLookupPlacedSrv)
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

        if (metadata is null
            || metadata.Kind != token.Kind
            || metadata.Resource != 0
            || metadata.Description is not { Length: 64 } view
            || metadata.Extra is not { Length: 56 } storage
            || ReadDescriptorUInt32(
                bytes: view,
                offset: 0)
            != 39
            || ReadDescriptorUInt32(
                bytes: view,
                offset: 4)
            != 1
            || ReadDescriptorUInt32(
                bytes: view,
                offset: 8)
            != 5768
            || ReadDescriptorUInt32(
                bytes: view,
                offset: 24)
            != 72
            || ReadDescriptorUInt32(
                bytes: view,
                offset: 28)
            != 0
            || ReadDescriptorUInt32(
                bytes: view,
                offset: 32)
            != 1
            || ReadDescriptorUInt32(
                bytes: storage,
                offset: 0)
            != 1
            || BinaryPrimitives.ReadUInt64LittleEndian(source: storage.AsSpan(start: 16))
            != LightingLookupBufferBytes)
        {
            return false;
        }

        // The native vertex reads only feed unused TEXCOORD1. Do not infer the
        // raw first-element encoding from the desktop SRV union. The placed address
        // is checked for accessibility; no guessed constants enter the host shader.
        var address = BinaryPrimitives.ReadUInt64LittleEndian(source: view.AsSpan(start: 40));

        if (address == 0 || address > (ulong)nint.MaxValue - LightingLookupBufferBytes)
        {
            return false;
        }

        if (!verifyReadable)
        {
            return true;
        }

        Span<byte> bytes = stackalloc byte[LightingLookupBufferBytes];

        return TryReadGuestMemory(
                address: address,
                destination: bytes)
            && TryReadMappingRecord(
                address: handle,
                result: out DescriptorToken after)
            && after.Tag == token.Tag
            && after.Kind == token.Kind
            && after.Id == token.Id;
    }

    private static bool HasLightingLookupState(
        GraphicsPipelineMetadata metadata,
        uint format)
    {
        const uint requiredStates = (1U << 8)
            | (1U << 9)
            | (1U << 10)
            | (1U << 14)
            | (1U << 15)
            | (1U << 16)
            | (1U << 17)
            | (1U << 21);

        if (metadata.State.Count != 8)
        {
            return false;
        }

        var seen = 0U;

        foreach (var record in metadata.State)
        {
            var payload = ShaderPipelinePayloadSize(kind: record.Kind);

            if (payload == 0
                || record.Bytes.Length != ((payload + 11) & ~7)
                || BinaryPrimitives.ReadUInt32LittleEndian(source: record.Bytes) != record.Kind
                || (seen & (1U << (int)record.Kind)) != 0)
            {
                return false;
            }

            var state = record.Bytes.AsSpan(
                start: sizeof(uint),
                length: payload);

            var valid = (D3D12_PIPELINE_STATE_SUBOBJECT_TYPE)record.Kind switch
            {
                D3D12_PIPELINE_STATE_SUBOBJECT_TYPE.D3D12_PIPELINE_STATE_SUBOBJECT_TYPE_BLEND =>
                    HasLightingLookupColorWrites(
                        blend: MemoryMarshal.Read<D3D12_BLEND_DESC>(source: state),
                        format: format),
                D3D12_PIPELINE_STATE_SUBOBJECT_TYPE.D3D12_PIPELINE_STATE_SUBOBJECT_TYPE_SAMPLE_MASK =>
                    (BinaryPrimitives.ReadUInt32LittleEndian(source: state) & 1U) != 0,
                D3D12_PIPELINE_STATE_SUBOBJECT_TYPE.D3D12_PIPELINE_STATE_SUBOBJECT_TYPE_RASTERIZER =>
                    HasLightingLookupRasterCoverage(
                        rasterizer: MemoryMarshal.Read<D3D12_RASTERIZER_DESC>(source: state)),
                var _ => IsPipelineStateCompatible(
                    record: record,
                    rectangle: false,
                    allowDepthless: true,
                    colorFormat: format)
            };

            if (!valid)
            {
                return false;
            }

            seen |= 1U << (int)record.Kind;
        }

        return seen == requiredStates && HasDisabledDepthStencil(pipeline: metadata);
    }

    private static bool HasLightingLookupColorWrites(
        D3D12_BLEND_DESC blend,
        uint format)
    {
        const D3D12_COLOR_WRITE_ENABLE rgb = D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_RED
            | D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_GREEN
            | D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_BLUE;

        const D3D12_COLOR_WRITE_ENABLE rg = D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_RED
            | D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_GREEN;

        var channels = format switch
        {
            LightingLookupRg or LightingLookupRgUnorm => rg,
            LightingLookupRgb => rgb,
            var _ => D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_ALL
        };

        var target = blend.RenderTarget[0];

        return !blend.AlphaToCoverageEnable
            && !target.BlendEnable
            && !target.LogicOpEnable
            && ((D3D12_COLOR_WRITE_ENABLE)target.RenderTargetWriteMask & channels) == channels;
    }

    private static bool HasLightingLookupRasterCoverage(
        in D3D12_RASTERIZER_DESC rasterizer)
    {
        return rasterizer.FillMode == D3D12_FILL_MODE.D3D12_FILL_MODE_SOLID
            && rasterizer.CullMode == D3D12_CULL_MODE.D3D12_CULL_MODE_NONE
            && rasterizer.ForcedSampleCount == 0
            && rasterizer.ConservativeRaster
            == D3D12_CONSERVATIVE_RASTERIZATION_MODE.D3D12_CONSERVATIVE_RASTERIZATION_MODE_OFF;
    }

    private static (nint Root, nint Pipeline) GetLightingLookupPipeline(
        GraphicsPipelineMetadata metadata,
        LightingLookupProgram program,
        uint format)
    {
        lock (LightingLookupPipelineGate)
        {
            var key = (program.Hash, format);

            if (LightingLookupPipelines.TryGetValue(
                    key: key,
                    value: out var pipeline))
            {
                return pipeline;
            }

            pipeline = CreateLightingLookupPipeline(
                metadata: metadata,
                program: program,
                format: format);

            if (pipeline.Pipeline != 0)
            {
                LightingLookupPipelines.Add(
                    key: key,
                    value: pipeline);
            }

            return pipeline;
        }
    }

    private static (nint Root, nint Pipeline) CreateLightingLookupPipeline(
        GraphicsPipelineMetadata metadata,
        LightingLookupProgram program,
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

        if (vertex is null || pixel is null)
        {
            return default((nint Root, nint Pipeline));
        }

        var signature = new D3D12_VERSIONED_ROOT_SIGNATURE_DESC
            { Version = D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1_1 };

        signature.Anonymous.Desc_1_1 = new D3D12_ROOT_SIGNATURE_DESC1();
        nint blob = 0, errors = 0, pipeline = 0;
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
                return default((nint Root, nint Pipeline));
            }

            var bytes = ReadShaderBlob(
                blob: blob,
                limit: MaximumRootSignatureBytes);

            var iid = RootSignatureId;

            fixed (byte* data = bytes)
            {
                if (CreateWorkbenchRootSignature(
                        nodes: 0,
                        data: data,
                        size: (nuint)bytes.Length,
                        iid: &iid,
                        root: &root)
                    < 0
                    || root == null)
                {
                    return default((nint Root, nint Pipeline));
                }
            }

            pipeline = CreatePipelineCandidate(
                root: root,
                vertexShader: vertex,
                pixelShader: pixel,
                pipeline: metadata,
                report: Console.Error,
                allowDepthless: true,
                colorFormat: format);

            if (pipeline == 0)
            {
                return default((nint Root, nint Pipeline));
            }

            var result = ((nint)root, pipeline);
            root = null;
            pipeline = 0;

            return result;
        }
        finally
        {
            ReleaseHostObject(value: pipeline);
            ReleaseHostObject(value: (nint)root);
            ReleaseHostObject(value: errors);
            ReleaseHostObject(value: blob);
        }
    }

    private static void ExecuteLightingLookup(
        nint queue,
        LightingLookupDraw draw)
    {
        var target = draw.Target;

        if (queue == 0
            || !IsResource(value: target.Resource)
            || ((ResourceObject*)target.Resource)->Generation != target.ResourceGeneration
            || ((ResourceObject*)target.Resource)->HostResource != target.Host
            || !TryReadLightingLookupVertexDescriptor(
                handle: draw.VertexDescriptor,
                verifyReadable: true)
            || !CheckDecorationDestination(
                resource: target.Resource,
                subresource: 0,
                queue: queue,
                diagnostic: out var _))
        {
            throw new InvalidOperationException(
                message: "Lighting lookup target or vertex descriptor changed before submission.");
        }

        using var utility = AcquireUtilityContext(
            uploadBytes: 0,
            descriptorCount: 0);

        RecordLightingLookupPass(
            list: utility.List,
            draw: draw,
            destinationState: ColorPassCommonState);

        utility.SubmitAndWait(queue: queue);

        if (!IsResource(value: target.Resource)
            || ((ResourceObject*)target.Resource)->Generation != target.ResourceGeneration
            || ((ResourceObject*)target.Resource)->HostResource != target.Host)
        {
            throw new InvalidOperationException(message: "Lighting lookup target changed before completion.");
        }

        PublishLightingLookupCompletion(
            queue: queue,
            draw: draw);

        Interlocked.Increment(location: ref _draws);

        Console.Error.WriteLine(
            value: $"[graphics] IRX-LIGHTING-LOOKUP GPU COMPLETED: {draw.ProgramName}; "
            + $"generation={target.ResourceGeneration}; authoritative={!draw.Diagnostic}; "
            + $"diagnostic={draw.Diagnostic}.");
    }

    private static void PublishLightingLookupCompletion(
        nint queue,
        in LightingLookupDraw draw)
    {
        if (draw.Diagnostic)
        {
            MarkDecorationDiagnosticWrite(
                queue: queue,
                resource: draw.Target.Resource,
                subresource: draw.Target.Subresource);
        }
        else
        {
            PublishCompleteColorMip(
                queue: queue,
                resource: draw.Target.Resource,
                mip: draw.Target.Subresource);
        }
    }

    private static void RecordLightingLookupPass(
        nint list,
        in LightingLookupDraw draw,
        uint destinationState)
    {
        var commands = (ID3D12GraphicsCommandList*)list;
        var viewport = draw.Viewport;
        var scissor = draw.Scissor;
        Span<ColorPassAttachment> attachments = [draw.Target];
        commands->SetGraphicsRootSignature(pRootSignature: (ID3D12RootSignature*)draw.Root);
        commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)draw.Pipeline);
        commands->IASetPrimitiveTopology(PrimitiveTopology: D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);

        commands->RSSetViewports(
            NumViewports: 1,
            pViewports: &viewport);

        commands->RSSetScissorRects(
            NumRects: 1,
            pRects: &scissor);

        BindColorPassAttachments(
            list: list,
            attachments: attachments,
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
            list: list,
            resource: draw.Target.Host,
            before: ColorPassTargetState,
            after: destinationState,
            subresource: draw.Target.Subresource);
    }
}
