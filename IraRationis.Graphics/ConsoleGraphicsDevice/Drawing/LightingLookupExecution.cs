/*
 * @file LightingLookupExecution.cs
 * @description Strict, opt-in lowering of the captured procedural lighting lookup draw.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Buffers.Binary;
using System.Security.Cryptography;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Raster;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const uint LightingLookupExtent = 256;
    private const uint LightingLookupFormat = (uint)DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT;
    private const uint LightingLookupVertexTable = 1;
    private const uint LightingLookupPlacedSrv = 70;
    private const int LightingLookupBufferBytes = 288;
    private static readonly bool LightingLookupEnabled =
        Environment.GetEnvironmentVariable("IRX_EXPERIMENTAL_LIGHTING_LOOKUP") == "1";
    private static readonly Lock LightingLookupPipelineGate = new();
    private static (nint Root, nint Pipeline) _lightingLookupPipeline;

    private static bool TryRecordLightingLookup(nint self, RecordedCommandState state, uint vertices,
        uint instances, uint first, uint firstInstance)
    {
        GraphicsPipelineMetadata? metadata;

        lock (PipelineGate)
        {
            _ = GraphicsPipelines.TryGetValue(state.Pipeline, out metadata);
        }

        if (metadata is null || metadata.Shaders.Count != 2 ||
            !metadata.Shaders.Any(static shader => shader.Stage == 1 && shader.Hash == LightingLookupCompiler.VertexHash) ||
            !metadata.Shaders.Any(static shader => shader.Stage == 2 && shader.Hash == LightingLookupCompiler.PixelHash))
        {
            return false;
        }

        if (!LightingLookupEnabled)
        {
            return RejectLightingLookup("candidate disabled; IRX_EXPERIMENTAL_LIGHTING_LOOKUP=1 enables diagnostic execution");
        }

        if (_host == null || Host(self) == 0 || *(uint*)(self + 0x10) != 0 ||
            !metadata.IsStream || !metadata.CompleteStream || metadata.InputLayout is { Length: > 0 } ||
            metadata.Root == 0 || metadata.Root != state.Graphics.Signature || !IsRootSignature(metadata.Root) ||
            Convert.ToHexString(SHA256.HashData(RootSignatureBlob(metadata.Root))) != LightingLookupCompiler.RootHash ||
            !HasLightingLookupState(metadata) || state.Topology != 4 || vertices != 3 || instances != 1 ||
            first != 0 || firstInstance != 0 || state.Vertices.Count != 0 || state.Targets.Length != 1 ||
            state.Depth.HasValue || state.Viewports is not [var viewport] || state.Scissors is not [var scissor] ||
            viewport.TopLeftX != 0 || viewport.TopLeftY != 0 || viewport.Width != LightingLookupExtent ||
            viewport.Height != LightingLookupExtent || viewport.MinDepth != 0 || viewport.MaxDepth != 1 ||
            scissor.left != 0 || scissor.top != 0 || scissor.right != LightingLookupExtent ||
            scissor.bottom != LightingLookupExtent || state.MemoryBoundaries.Count >= MaximumMemoryOperations ||
            state.HostViews.Count >= MaximumCommandHostViews || state.Graphics.Tables.Count != 2 ||
            !state.Graphics.Tables.TryGetValue(LightingLookupVertexTable, out var descriptor) ||
            !TryReadLightingLookupVertexDescriptor(descriptor, false))
        {
            return RejectLightingLookup("fixed state, full coverage, or captured raw vertex descriptor differs");
        }

        Span<ColorPassAttachment> targets = stackalloc ColorPassAttachment[1];
        ReadOnlySpan<DXGI_FORMAT> formats = [DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT];

        if (!TryResolveColorPassAttachments(self, state.Targets, formats, LightingLookupExtent,
                LightingLookupExtent, 0, 0, targets, true) || !targets[0].CoversResource ||
            targets[0].Subresource != 0 || targets[0].Resource == 0)
        {
            return RejectLightingLookup("full RGBA16_FLOAT target unavailable");
        }

        var target = (ResourceObject*)targets[0].Resource;

        if (target->Description is not { Dimension: 3, Format: LightingLookupFormat, MipLevels: 1,
                DepthOrArraySize: 1, SampleCount: 1, SampleQuality: 0 } ||
            (target->Description.Flags & 7U) != 1U || target->Address == 0)
        {
            return RejectLightingLookup("target resource shape or flags differ");
        }

        var pipeline = GetLightingLookupPipeline(metadata);

        if (pipeline.Root == 0 || pipeline.Pipeline == 0)
        {
            return RejectLightingLookup("host shader or pipeline creation failed");
        }

        state.RetainObject(targets[0].Resource);
        var draw = new LightingLookupDraw(targets[0], descriptor, viewport, scissor, pipeline.Root, pipeline.Pipeline);
        SealMemoryBoundary(self, state, null, null, new DeferredCopy(0, 0, 0, LightingLookup: draw));
        TraceGraphicsSuccess("[graphics] IRX-LIGHTING-LOOKUP RECORDED: 256x256; diagnostic candidate.");

        return true;
    }

    private static bool RejectLightingLookup(string reason)
    {
        Console.Error.WriteLine($"[graphics] IRX-LIGHTING-LOOKUP refused: {reason}.");

        return false;
    }

    private static bool TryReadLightingLookupVertexDescriptor(ulong handle, bool verifyReadable)
    {
        if (handle == 0 || !TryReadMappingRecord(handle, out DescriptorToken token) ||
            token.Tag != DescriptorTag || token.Kind != LightingLookupPlacedSrv)
        {
            return false;
        }

        DescriptorMetadata? metadata;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(token.Id, out metadata);
        }

        if (metadata is null || metadata.Kind != token.Kind || metadata.Resource != 0 ||
            metadata.Description is not { Length: 64 } view || metadata.Extra is not { Length: 56 } storage ||
            ReadDescriptorUInt32(view, 0) != 39 || ReadDescriptorUInt32(view, 4) != 1 ||
            ReadDescriptorUInt32(view, 8) != 5768 || ReadDescriptorUInt32(view, 24) != 72 ||
            ReadDescriptorUInt32(view, 28) != 0 || ReadDescriptorUInt32(view, 32) != 1 ||
            ReadDescriptorUInt32(storage, 0) != 1 || BinaryPrimitives.ReadUInt64LittleEndian(storage.AsSpan(16)) != LightingLookupBufferBytes)
        {
            return false;
        }

        // The native vertex reads only feed unused TEXCOORD1. Do not infer the
        // raw first-element encoding from the desktop SRV union. The placed address
        // is checked for accessibility; no guessed constants enter the host shader.
        var address = BinaryPrimitives.ReadUInt64LittleEndian(view.AsSpan(40));

        if (address == 0 || address > (ulong)nint.MaxValue - LightingLookupBufferBytes)
        {
            return false;
        }

        if (!verifyReadable)
        {
            return true;
        }

        Span<byte> bytes = stackalloc byte[LightingLookupBufferBytes];

        return TryReadGuestMemory(address, bytes) && TryReadMappingRecord(handle, out DescriptorToken after) &&
               after.Tag == token.Tag && after.Kind == token.Kind && after.Id == token.Id;
    }

    private static bool HasLightingLookupState(GraphicsPipelineMetadata metadata)
    {
        if (metadata.State.Count != 8)
        {
            return false;
        }

        var seen = 0U;

        foreach (var record in metadata.State)
        {
            // Hash only the standard fixed-state payload, not trailing ABI padding.
            var expected = record.Kind switch
            {
                8 => "2640065AC0855FAC5DD89E41A5F831063EFBC24124ABC28B41D51E7DD9E680E1",
                9 => "608F0C3B9C90916263BD2827439494A8C48BACBA1976961298B3D9F547DC6BC0",
                10 => "242741128D92190FF943DE3B7CC6D1B8A40A761681431832F9B7516CB59FB10A",
                14 => "97A41570C2C86ACE150DAC6053CF44A586205034B583B2A39B3BDF8C4414C579",
                15 => "8BE7FBBAFDC76E7099BD0FD9517019DFBCF66BD058B592D2307F259AAA0574F4",
                16 => "5EB6DA0E0E522104C6D50B0748E6893762F7F2C00A7163A46CCBB535BFD61A0D",
                17 => "FE8F3E631479853828E52C07CE46589849BB8B0802208A2603690DA58F88A1FB",
                21 => "3FC19AEF619528D350F2985F41D388C4D6645E65179CB8AC2B6EA884F1B1390B",
                _ => null
            };
            var payload = ShaderPipelinePayloadSize(record.Kind);

            if (expected is null || payload == 0 || record.Bytes.Length != ((payload + 11) & ~7) ||
                (seen & (1U << (int)record.Kind)) != 0 ||
                Convert.ToHexString(SHA256.HashData(record.Bytes.AsSpan(0, payload + 4))) != expected)
            {
                return false;
            }

            seen |= 1U << (int)record.Kind;
        }

        return true;
    }

    private static (nint Root, nint Pipeline) GetLightingLookupPipeline(GraphicsPipelineMetadata metadata)
    {
        lock (LightingLookupPipelineGate)
        {
            if (_lightingLookupPipeline.Pipeline != 0)
            {
                return _lightingLookupPipeline;
            }

            _lightingLookupPipeline = CreateLightingLookupPipeline(metadata);

            return _lightingLookupPipeline;
        }
    }

    private static (nint Root, nint Pipeline) CreateLightingLookupPipeline(GraphicsPipelineMetadata metadata)
    {
        var vertex = CompileHostShader(LightingLookupCompiler.VertexSource, "vs_5_1", Console.Error);
        var pixel = CompileHostShader(LightingLookupCompiler.PixelSource, "ps_5_1", Console.Error);

        if (vertex is null || pixel is null)
        {
            return default;
        }

        var signature = new D3D12_VERSIONED_ROOT_SIGNATURE_DESC { Version = D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1_1 };
        signature.Anonymous.Desc_1_1 = new D3D12_ROOT_SIGNATURE_DESC1();
        nint blob = 0, errors = 0, pipeline = 0;
        void* root = null;

        try
        {
            if (SerializeWorkbenchRoot(&signature, &blob, &errors) < 0 || blob == 0)
            {
                return default;
            }

            var bytes = ReadShaderBlob(blob, MaximumRootSignatureBytes);
            var iid = RootSignatureId;

            fixed (byte* data = bytes)
            {
                if (CreateWorkbenchRootSignature(0, data, (nuint)bytes.Length, &iid, &root) < 0 || root == null)
                {
                    return default;
                }
            }

            pipeline = CreatePipelineCandidate(root, vertex, pixel, metadata, Console.Error,
                allowDepthless: true, colorFormat: LightingLookupFormat);

            if (pipeline == 0)
            {
                return default;
            }

            var result = ((nint)root, pipeline);
            root = null;
            pipeline = 0;

            return result;
        }
        finally
        {
            ReleaseHostObject(pipeline);
            ReleaseHostObject((nint)root);
            ReleaseHostObject(errors);
            ReleaseHostObject(blob);
        }
    }

    private static void ExecuteLightingLookup(nint queue, LightingLookupDraw draw)
    {
        var target = draw.Target;

        if (queue == 0 || !IsResource(target.Resource) ||
            ((ResourceObject*)target.Resource)->Generation != target.ResourceGeneration ||
            ((ResourceObject*)target.Resource)->HostResource != target.Host ||
            !TryReadLightingLookupVertexDescriptor(draw.VertexDescriptor, true) ||
            !CheckDecorationDestination(target.Resource, 0, queue, out _))
        {
            throw new InvalidOperationException("Lighting lookup target or vertex descriptor changed before submission.");
        }

        using var utility = AcquireUtilityContext(0, 0);
        var commands = (ID3D12GraphicsCommandList*)utility.List;
        var viewport = draw.Viewport;
        var scissor = draw.Scissor;
        Span<ColorPassAttachment> attachments = [target];
        commands->SetGraphicsRootSignature((ID3D12RootSignature*)draw.Root);
        commands->SetPipelineState((ID3D12PipelineState*)draw.Pipeline);
        commands->IASetPrimitiveTopology((D3D_PRIMITIVE_TOPOLOGY)4);
        commands->RSSetViewports(1, &viewport);
        commands->RSSetScissorRects(1, &scissor);
        BindColorPassAttachments(utility.List, attachments, null);
        commands->DrawInstanced(3, 1, 0, 0);
        commands->OMSetRenderTargets(0, null, false, null);
        TransitionHostResource(utility.List, target.Host, ColorPassTargetState, ColorPassCommonState, 0);
        utility.SubmitAndWait(queue);

        if (!IsResource(target.Resource) || ((ResourceObject*)target.Resource)->Generation != target.ResourceGeneration ||
            ((ResourceObject*)target.Resource)->HostResource != target.Host)
        {
            throw new InvalidOperationException("Lighting lookup target changed before completion.");
        }

        // No guest numeric differential yet. Never publish this as authoritative.
        MarkDecorationDiagnosticWrite(queue, target.Resource, 0);
        Interlocked.Increment(ref _draws);
        Console.Error.WriteLine($"[graphics] IRX-LIGHTING-LOOKUP GPU COMPLETED: generation={target.ResourceGeneration}; diagnostic=True.");
    }
}
