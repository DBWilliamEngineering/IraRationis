// /*
//  * @file DecorationAtlasDraw.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\DecorationAtlasDraw.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Raster;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const uint AtlasFormat = 29;

    private const uint AtlasWritableSlots = 0b00001;

    private const uint SparseBlendWritableSlots = 0b00101;

    private const uint ColorAndNormalWritableSlots = 0b00011;

    private const int MaterialBaseOffset = 0x20;

    private const int MaterialBaseStride = 0x10;

    private const int GuestDecorationTargetCount = DecorationMaterialFamily.BoundTargetCount;

    private const int AtlasUploadHeaderBytes = 16;

    private const int AtlasLayerSamplerOffset = 0x58;

    private const uint AtlasShaderRead = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;

    private const string AtlasRootHash = "8C104ACA2E456DAAA1BEA0E98364F76F9D22D1FEBCDDB5AAE66A92CE965168C2";

    // A verified family member has one identity per output mask. Never reuse
    // another member's decoded native binding coordinates by pass alone.
    private const int FamilyBindingPlanStart = (int)DecorationMaterialPass.MaterialFamily;

    private const int FamilyBindingPlanCount = (DecorationMaterialFamily.MaximumOutputMask >> 1) + 1;

    private static readonly Lazy<(nint Root, nint Pipeline)> AtlasPipeline = new(valueFactory: CreateAtlasPipeline);

    private static readonly Lazy<(nint Root, nint Pipeline)> DecorationBlendPipeline =
        new(
            valueFactory: () => CreateDecorationMaterialPipeline(
                pixelSource: DecorationBlendCompiler.PixelSource,
                pass: DecorationMaterialPass.SparseBlend));
    private static readonly Lazy<(nint Root, nint Pipeline)> DecorationNormalPipeline =
        new(
            valueFactory: () => CreateDecorationMaterialPipeline(
                pixelSource: DecorationNormalCompiler.PixelSource,
                pass: DecorationMaterialPass.ColorAndNormal));
    private static readonly Lazy<(nint Root, nint Pipeline)>[] DecorationFamilyPipelines =
        CreateDecorationFamilyPipelines();

    private static long _atlasCompleted;

    private static long _decorationBlendCompleted;

    private static long _decorationNormalCompleted;

    private static long _decorationFamilyCompleted;

    private static readonly Lock AtlasBindingGate = new();

    private static readonly DecorationBindingPlan?[] AtlasBindingPlans =
        new DecorationBindingPlan?[FamilyBindingPlanStart + FamilyBindingPlanCount];

    private static readonly int[] AtlasSnapshotCounts = new int[FamilyBindingPlanStart + 1];

    private static uint GetDecorationWritableSlots(
        DecorationMaterialPass pass,
        byte familyMask = 0)
    {
        return pass switch
        {
            DecorationMaterialPass.Atlas => AtlasWritableSlots,
            DecorationMaterialPass.SparseBlend => SparseBlendWritableSlots,
            DecorationMaterialPass.ColorAndNormal => ColorAndNormalWritableSlots,
            DecorationMaterialPass.MaterialFamily => familyMask,
            var _ => throw new ArgumentOutOfRangeException(paramName: nameof(pass))
        };
    }

    private static (nint Root, nint Pipeline) GetDecorationMaterialPipeline(
        DecorationMaterialPass pass,
        byte familyMask = 0)
    {
        return pass switch
        {
            DecorationMaterialPass.Atlas => AtlasPipeline.Value,
            DecorationMaterialPass.SparseBlend => DecorationBlendPipeline.Value,
            DecorationMaterialPass.ColorAndNormal => DecorationNormalPipeline.Value,
            DecorationMaterialPass.MaterialFamily => DecorationFamilyPipelines[familyMask >> 1].Value,
            var _ => throw new ArgumentOutOfRangeException(paramName: nameof(pass))
        };
    }

    private static string GetDecorationPassName(
        DecorationMaterialPass pass)
    {
        return pass switch
        {
            DecorationMaterialPass.Atlas => "IRX-ATLAS",
            DecorationMaterialPass.SparseBlend => "Decoration blend",
            DecorationMaterialPass.ColorAndNormal => "Decoration color/normal",
            DecorationMaterialPass.MaterialFamily => "Decoration material family",
            var _ => throw new ArgumentOutOfRangeException(paramName: nameof(pass))
        };
    }

    private static bool HasAtlasState(
        GraphicsPipelineMetadata metadata,
        DecorationMaterialPass pass)
    {
        if (!metadata.IsStream
            || !metadata.CompleteStream
            || metadata.State.Count != 8
            || metadata
                .State.Select(selector: static s => s.Kind)
                .Distinct()
                .Count()
            != 8
            || metadata.InputLayout is { Length: > 0 })
        {
            return false;
        }

        var blendIdentity = pass switch
        {
            DecorationMaterialPass.Atlas => "B16CD535827E38638648A7E9E800758FB23B7C226FF56FDA68D5EEE4EBDF2FEE",
            DecorationMaterialPass.SparseBlend => "FD498AD1EB01A6F37A15238F976D0DD92770661A3685E511C033245F19DB5CDE",
            DecorationMaterialPass.ColorAndNormal => "B6A7DB9A5B6617A1EEC1CF2631E5243D8C4A59CE7E98C0BDB20B0514EEFC68E2",
            DecorationMaterialPass.MaterialFamily => null,
            var _ => throw new ArgumentOutOfRangeException(paramName: nameof(pass))
        };

        foreach (var record in metadata.State)
        {
            if (record.Kind == 8 && pass == DecorationMaterialPass.MaterialFamily)
            {
                continue;
            }

            var expected = record.Kind switch
            {
                8 => blendIdentity,
                9 => "608F0C3B9C90916263BD2827439494A8C48BACBA1976961298B3D9F547DC6BC0",
                10 => "242741128D92190FF943DE3B7CC6D1B8A40A761681431832F9B7516CB59FB10A",
                14 => "97A41570C2C86ACE150DAC6053CF44A586205034B583B2A39B3BDF8C4414C579",
                15 => "292CD5A1C86C9A8CB11DF0C8295CFA68AB43026326B83002AFFA9FDA6991552D",
                16 => "5EB6DA0E0E522104C6D50B0748E6893762F7F2C00A7163A46CCBB535BFD61A0D",
                17 => "22840BC055753E10B21378EB09502903DAD67937C6A17364D32966E82AF65671",
                21 => "FA392FDEDA7F4778A344EF048945CF41B564479BD84975EF6021045052BA27B3",
                var _ => null
            };

            if (!PipelineStateIdentity.Matches(
                    kind: record.Kind,
                    bytes: record.Bytes,
                    expected: expected))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryRecordDecorationMaterialDraw(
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

        if (metadata == null
            || metadata.Shaders.Count != 2
            || !metadata.Shaders.Any(
                predicate: static s => s.Stage == 1 && s.Hash == DecorationAtlasCompiler.VertexHash))
        {
            return false;
        }

        var pixel = metadata.Shaders.SingleOrDefault(predicate: static shader => shader.Stage == 2);

        if (pixel == null)
        {
            return false;
        }

        // The sparse color/secondary program is a verified family member.
        // Its full material semantics require the shared packer and renderer.
        // Retain the old sparse implementation only for its isolated probes.
        var pass = pixel.Hash == DecorationAtlasCompiler.PixelHash
            ? DecorationMaterialPass.Atlas
            : DecorationMaterialPass.MaterialFamily;

        byte familyMask = 0;

        if (pass == DecorationMaterialPass.MaterialFamily
            && !TryReadDecorationFamilyMask(
                metadata: metadata,
                pixel: pixel,
                mask: out familyMask))
        {
            return false;
        }

        if (_host == null
            || Host(value: self) == 0
            || *(uint*)(self + 0x10) != 0
            || !HasAtlasState(
                metadata: metadata,
                pass: pass)
            || metadata.Root == 0
            || metadata.Root != state.Graphics.Signature
            || !IsRootSignature(value: metadata.Root)
            || Convert.ToHexString(inArray: SHA256.HashData(source: RootSignatureBlob(value: metadata.Root)))
            != AtlasRootHash
            || state.Topology != 4
            || vertices != 3
            || instances != 1
            || first != 0
            || firstInstance != 0
            || state.Targets.Length != GuestDecorationTargetCount
            || state.Depth.HasValue
            || state.Vertices.Count != 0
            || state.Viewports is not [var viewport]
            || state.Scissors is not [var scissor]
            || viewport.TopLeftX != 0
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
            || state.MemoryBoundaries.Count >= MaximumMemoryOperations
            || state.HostViews.Count >= MaximumCommandHostViews)
        {
            return RejectAtlas(reason: "fixed pipeline, root, full mip coverage or draw arguments differ");
        }

        if (!TryGetAtlasBindingPlan(
                pixel: pixel,
                pass: pass,
                familyMask: familyMask,
                plan: out var bindingPlan)
            || bindingPlan == null
            || !state.Graphics.Tables.TryGetValue(
                key: bindingPlan.Slot,
                value: out var table)
            || bindingPlan.MaterialOffset > ulong.MaxValue - table
            || bindingPlan.ConstantOffset > ulong.MaxValue - table)
        {
            return RejectAtlas(reason: "native shader binding plan");
        }

        var heaps = state.Heaps.ToArray();
        var materialHandle = table + bindingPlan.MaterialOffset;
        var constantHandle = table + bindingPlan.ConstantOffset;

        // Console root tables carry raw guest addresses, whereas the direct-indexed
        // resource/sampler arrays use the separately bound heaps. Do not force root
        // tables to belong to that global heap; validate their real tokens at submit.
        if (materialHandle == 0
            || constantHandle == 0
            || (materialHandle & 31) != 0
            || (constantHandle & 31) != 0
            || materialHandle > (ulong)nint.MaxValue - 32
            || constantHandle > (ulong)nint.MaxValue - 32)
        {
            return RejectAtlas(reason: "native root table address alignment or extent");
        }

        ReadOnlySpan<DXGI_FORMAT> formats =
        [
            DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM_SRGB, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
            DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
            DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM
        ];

        var writableSlots = GetDecorationWritableSlots(
            pass: pass,
            familyMask: familyMask);

        var targetCount = BitOperations.Log2(value: writableSlots) + 1;
        var targets = new ColorPassAttachment[targetCount];

        if (!TryResolveColorPassAttachments(
                list: self,
                handles: state.Targets.AsSpan(
                    start: 0,
                    length: targetCount),
                formats: formats[..targetCount],
                width: (ulong)viewport.Width,
                height: (uint)viewport.Height,
                excludedSource: 0,
                excludedDepth: 0,
                attachments: targets,
                allowMipViews: true,
                writableSlots: writableSlots))
        {
            return RejectAtlas(reason: "RTV0 mip view or extent");
        }

        foreach (var target in targets)
        {
            if (target.Resource != 0
                && (!SupportsColorSubresourceTracking(resource: ((ResourceObject*)target.Resource)->Description)
                    || ((ResourceObject*)target.Resource)->Description.DepthOrArraySize != 1))
            {
                return RejectAtlas(reason: "decoration output requires a single-slice tracked mip texture");
            }
        }

        if (GetDecorationMaterialPipeline(
                    pass: pass,
                    familyMask: familyMask)
                .Pipeline
            == 0)
        {
            return RejectAtlas(reason: "host shader compilation or PSO creation");
        }

        foreach (var heap in heaps)
        {
            state.RetainObject(value: heap);
        }

        var draw = new DecorationAtlasDraw(
            State: state,
            Heaps: heaps,
            MaterialHandle: materialHandle,
            ConstantsHandle: constantHandle,
            Targets: targets,
            Viewport: viewport,
            Scissor: scissor,
            Pass: pass,
            WritableOutputs: (byte)writableSlots);

        SealMemoryBoundary(
            self: self,
            state: state,
            write: null,
            wait: null,
            copy: new DeferredCopy(
                Destination: 0,
                Source: 0,
                Size: 0,
                DecorationAtlas: draw));

        var passName = GetDecorationPassName(pass: pass);

        TraceGraphicsSuccess(
            message: $"[graphics] {passName}: RECORDED mip={targets[0].Subresource}; "
            + $"writeMask=0x{writableSlots:X}; generation={targets[0].ResourceGeneration}.");

        return true;
    }

    private static bool TryReadDecorationFamilyMask(
        GraphicsPipelineMetadata metadata,
        PipelineShader pixel,
        out byte mask)
    {
        mask = 0;

        if (metadata.State.FirstOrDefault(predicate: static record => record.Kind == 8) is not { } blend
            || metadata.State.FirstOrDefault(predicate: static record => record.Kind == 15) is not { } formats)
        {
            return false;
        }

        try
        {
            if (ShaderContainer
                    .Parse(memory: pixel.Container.Bytes)
                    .Part(fourCc: "OSG1") is not { } outputs
                || !SparseColorOutputLayout.TryRead(
                    signature: outputs.Data.Span,
                    blend: blend.Bytes,
                    formats: formats.Bytes,
                    layout: out var layout,
                    requireFullWrites: true)
                || layout.BoundSlots != GuestDecorationTargetCount
                || layout.ShaderOutputs != layout.WritableOutputs
                || !DecorationMaterialFamily.MatchesVerifiedProgram(
                    hash: pixel.Hash,
                    outputMask: layout.WritableOutputs))
            {
                return false;
            }

            mask = layout.WritableOutputs;

            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static Lazy<(nint Root, nint Pipeline)>[] CreateDecorationFamilyPipelines()
    {
        var variants = new Lazy<(nint Root, nint Pipeline)>[(DecorationMaterialFamily.MaximumOutputMask >> 1) + 1];

        for (var index = 0; index < variants.Length; index++)
        {
            var mask = (byte)((index << 1) | DecorationMaterialFamily.PrimaryOutput);

            variants[index] = new Lazy<(nint Root, nint Pipeline)>(
                valueFactory: () => CreateDecorationMaterialPipeline(
                    pixelSource: DecorationPackedChannelsCompiler.CreatePixelSource(writableOutputs: mask),
                    pass: DecorationMaterialPass.MaterialFamily,
                    familyMask: mask));
        }

        return variants;
    }

    private static bool TryGetAtlasBindingPlan(
        PipelineShader pixel,
        DecorationMaterialPass pass,
        byte familyMask,
        out DecorationBindingPlan? plan)
    {
        // The caller already verified the family identity and output signature.
        var index = pass == DecorationMaterialPass.MaterialFamily
            ? FamilyBindingPlanStart + (familyMask >> 1)
            : (int)pass;

        lock (AtlasBindingGate)
        {
            plan = AtlasBindingPlans[index];

            if (plan != null)
            {
                return true;
            }

            try
            {
                if (!TryDecodeDecorationBindingPlan(
                        container: ShaderContainer.Parse(memory: pixel.Container.Bytes),
                        plan: out plan))
                {
                    return false;
                }

                AtlasBindingPlans[index] = plan;

                return true;
            }
            catch (InvalidDataException exception)
            {
                return RejectAtlas(reason: exception.Message);
            }
        }
    }

    private static bool TryDecodeDecorationBindingPlan(
        ShaderContainer container,
        out DecorationBindingPlan? plan)
    {
        const uint tableResource = 3;
        const uint directHeapResource = 4;
        const uint materialKind = 0;
        const uint directHeapKind = 1;
        const uint constantKind = 2;
        const uint materialRegister = 19;
        const uint constantRegister = 4;
        const uint heapRegister = 15;
        const uint descriptorDwords = 4;
        plan = null;
        var programs = NativeProgramReader.Read(container: container);

        if (programs.Count != 1)
        {
            return false;
        }

        var bindings = NativeBindingMetadata.ReadArchiveResources(table: programs[index: 0].UsedResources);

        if (!NativeBindingMetadata.TryFindUnique(
                bindings: bindings,
                kind: materialKind,
                register: materialRegister,
                rootKind: tableResource,
                result: out var material)
            || !NativeBindingMetadata.TryFindUnique(
                bindings: bindings,
                kind: constantKind,
                register: constantRegister,
                rootKind: tableResource,
                result: out var constant)
            || !NativeBindingMetadata.TryFindUnique(
                bindings: bindings,
                kind: directHeapKind,
                register: heapRegister,
                rootKind: directHeapResource,
                result: out var _)
            || material.ShapeOrStride != DecorationAtlasCompiler.MaterialBytes
            || material.DescriptorDwords != descriptorDwords
            || constant.DescriptorDwords != descriptorDwords
            || material.Slot != constant.Slot
            || material.UserData != constant.UserData
            || !material.TryGetTableByteOffset(offset: out var materialOffset)
            || !constant.TryGetTableByteOffset(offset: out var constantOffset))
        {
            return false;
        }

        plan = new DecorationBindingPlan(
            Slot: material.Slot,
            MaterialOffset: materialOffset,
            ConstantOffset: constantOffset);

        return true;
    }

    private static bool RejectAtlas(
        string reason)
    {
        Console.Error.WriteLine(value: $"[graphics] IRX-ATLAS refused: {reason}.");

        return false;
    }

    private static bool TryReadAtlasSnapshot(
        DecorationAtlasDraw draw,
        Span<byte> constants,
        out byte[] materials,
        out int materialBytes,
        out string reason)
    {
        materials = [];
        materialBytes = 0;
        reason = "unavailable material or constant descriptor";

        if (!TryReadMappingRecord(
                address: draw.MaterialHandle,
                result: out DescriptorToken token)
            || !TryDescribeMeshPlacedBuffer(
                handle: draw.MaterialHandle,
                raw: false,
                buffer: out var buffer)
            || !TryReadConstantDescriptor(
                address: draw.ConstantsHandle,
                minimum: constants.Length,
                descriptor: out var cbv)
            || cbv.Size != constants.Length
            || buffer.Length > MeshInputLimit
            || buffer.Length <= 0
            || buffer.Address > ulong.MaxValue - (uint)buffer.Length)
        {
            return false;
        }

        // Snapshot only CPU-readable data after the preceding segment's fence. Do not
        // read a known GPU-writable range as if the CPU owned its latest contents.
        var rented = ArrayPool<byte>.Shared.Rent(minimumLength: buffer.Length);

        try
        {
            lock (GpuWritableBackingGate)
            {
                if (_gpuWritableBackingHistoryIncomplete
                    || HasGpuWritableBackingOverlap(
                        address: buffer.Address,
                        bytes: (ulong)buffer.Length)
                    || HasGpuWritableBackingOverlap(
                        address: cbv.Address,
                        bytes: (ulong)constants.Length))
                {
                    reason = "CPU ownership could not be proved for the material or constants";

                    return false;
                }

                if (!TryReadGuestMemory(
                        address: buffer.Address,
                        destination: rented.AsSpan(
                            start: 0,
                            length: buffer.Length))
                    || !TryReadGuestMemory(
                        address: cbv.Address,
                        destination: constants))
                {
                    reason = "material or constant bytes were unreadable";

                    return false;
                }
            }

            if (!TryReadMappingRecord(
                    address: draw.MaterialHandle,
                    result: out DescriptorToken after)
                || after.Tag != token.Tag
                || after.Kind != token.Kind
                || after.Id != token.Id
                || !TryReadConstantDescriptor(
                    address: draw.ConstantsHandle,
                    minimum: constants.Length,
                    descriptor: out var next)
                || !MatchesConstantDescriptor(
                    leftDescriptor: cbv,
                    rightDescriptor: next))
            {
                reason = "material or constant descriptor changed during the snapshot";

                return false;
            }

            materials = rented;
            materialBytes = buffer.Length;
            reason = string.Empty;

            return true;
        }
        finally
        {
            if (materials.Length == 0)
            {
                ArrayPool<byte>.Shared.Return(array: rented);
            }
        }
    }

    private static void CaptureAtlasSnapshot(
        DecorationMaterialPass pass,
        ReadOnlySpan<byte> constants,
        ReadOnlySpan<byte> materials)
    {
        var directory = Environment.GetEnvironmentVariable(variable: "IRX_DRAW_CAPTURE_DIR");

        if (string.IsNullOrWhiteSpace(value: directory))
        {
            return;
        }

        var count = Interlocked.Increment(location: ref AtlasSnapshotCounts[(int)pass]);

        if (count > 8)
        {
            return;
        }

        try
        {
            var path = Path.Combine(
                path1: directory,
                path2: $"atlas-{pass}-{count:D2}-{Guid.NewGuid():N}");

            Directory.CreateDirectory(path: path);

            File.WriteAllBytes(
                path: Path.Combine(
                    path1: path,
                    path2: "constants.bin"),
                bytes: constants.ToArray());

            File.WriteAllBytes(
                path: Path.Combine(
                    path1: path,
                    path2: "materials.bin"),
                bytes: materials.ToArray());

            Console.Error.WriteLine(
                value: $"[graphics] IRX-ATLAS submission snapshot: {path}; bytes={materials.Length}.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(value: $"[graphics] IRX-ATLAS optional capture failed: {exception.Message}.");
        }
    }

    private static AtlasInput ResolveAtlasInput(
        nint queue,
        DecorationAtlasDraw draw,
        uint index)
    {
        if (!TryNativeHeapAddress(
                heaps: draw.Heaps,
                kind: 0,
                index: index,
                address: out var handle)
            || !TryGetTextureSource(
                state: draw.State,
                handle: handle,
                source: out var source)
            || source == null
            || !TryGetTextureView(
                source: source,
                viewFormat: out var format)
            || !SupportsHostTextureAccess(
                format: format,
                requiredSupport: D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_SAMPLE))
        {
            throw new InvalidOperationException(
                message: $"IRX-ATLAS texture index {index} is not a supported live Texture2D SRV.");
        }

        draw.State.RetainObject(value: source.Resource);

        if (MaterializeHostResource(
                value: source.Resource,
                host: out var host)
            < 0
            || host == 0
            || !IsTextureSourceCurrent(source: source))
        {
            throw new InvalidOperationException(
                message: $"IRX-ATLAS texture {index} materialization or generation changed.");
        }

        var resource = (ResourceObject*)source.Resource;

        var firstMip = source.Description is { } view
            ? ReadDescriptorUInt32(
                bytes: view,
                offset: 16)
            : 0U;

        var count = source.Description is { } viewBytes
            ? ReadDescriptorUInt32(
                bytes: viewBytes,
                offset: 20)
            : uint.MaxValue;

        count = count == uint.MaxValue
            ? resource->Description.MipLevels - firstMip
            : count;

        if (count == 0
            || firstMip >= resource->Description.MipLevels
            || count > resource->Description.MipLevels - firstMip)
        {
            throw new InvalidOperationException(message: "IRX-ATLAS texture mip range invalid.");
        }

        var feedback = false;

        foreach (var target in draw.Targets)
        {
            if (target.Resource != 0
                && host == target.Host
                && target.Subresource >= firstMip
                && target.Subresource - firstMip < count)
            {
                feedback = true;

                break;
            }
        }

        if (feedback
            && (format is not (28 or 29)
                || (source.Description is { } feedbackView
                    && ReadDescriptorUInt32(
                        bytes: feedbackView,
                        offset: 28)
                    != 0)))
        {
            throw new InvalidOperationException(
                message: "IRX-ATLAS feedback view requires RGBA8 and zero resource LOD clamp.");
        }

        var readiness = GetSampledTextureReadiness(
            binding: new PlanarColorTextureBinding(
                Source: source,
                Host: host),
            queue: queue);

        var diagnostic = false;

        if (readiness == SampledTextureReadiness.Diagnostic && AllowDecorationDiagnostics)
        {
            for (var mip = firstMip; mip < firstMip + count; mip++)
            {
                if (!TryReadDecorationProducer(
                        resource: source.Resource,
                        subresource: mip,
                        queue: queue,
                        diagnostic: out var diagnosticMip))
                {
                    throw new AtlasInputUnavailable(
                        reason: $"IRX-ATLAS diagnostic input mip {mip} has no ordered producer.");
                }

                diagnostic |= diagnosticMip;
            }
        }

        var gpuInput = readiness == SampledTextureReadiness.Ready || diagnostic;

        foreach (var target in draw.Targets)
        {
            if (target.Resource == 0 || host == target.Host)
            {
                continue;
            }

            var output = (ResourceObject*)target.Resource;

            if (!AreDisjointAtlasAllocations(
                    first: resource,
                    second: output))
            {
                throw new InvalidOperationException(
                    message: "Decoration source/output backing overlaps or has an unknown extent.");
            }

            if (gpuInput
                && !TryProveTextureTransferBacking(
                    source: resource,
                    destination: output,
                    proof: out var _,
                    reason: out var why))
            {
                throw new InvalidOperationException(
                    message: $"Decoration GPU source backing separation unproved: {why}.");
            }
        }

        if (!gpuInput)
        {
            if (readiness == SampledTextureReadiness.Invalid)
            {
                throw new InvalidOperationException(
                    message: $"IRX-ATLAS texture {index} has invalid resource identity.");
            }

            if (readiness != SampledTextureReadiness.Missing
                || (resource->Description.Flags & TextureGpuWriteFlags) != 0)
            {
                throw new AtlasInputUnavailable(reason: $"IRX-ATLAS texture {index} not ready: {readiness}.");
            }

            var binding = new PlanarColorTextureBinding(
                Source: source,
                Host: host);

            if (!UploadSampledTextureView(
                    queue: queue,
                    binding: binding,
                    failure: out var failure,
                    requireBackingIdentity: true))
            {
                Console.Error.WriteLine(
                    value: $"[graphics] IRX-ATLAS descriptor={index}; generation={source.Generation}; "
                    + $"address=0x{resource->Address:X}; firstMip={firstMip}; mips={count}; format={format}; "
                    + $"flags=0x{resource->Description.Flags:X}; layout=0x{resource->Description.Layout:X}.");

                ReportTextureBackingFailure(
                    queue: queue,
                    textures: [binding]);

                throw new AtlasInputUnavailable(reason: $"IRX-ATLAS texture {index} CPU upload refused: {failure}.");
            }
        }

        return new AtlasInput(
            Source: source,
            Host: host,
            FirstMip: firstMip,
            MipCount: count,
            Format: format,
            Feedback: feedback,
            Diagnostic: diagnostic);
    }

    private static bool AreDisjointAtlasAllocations(
        ResourceObject* first,
        ResourceObject* second)
    {
        return ResourceFootprint(
                description: first->Description,
                info: out var firstFootprint)
            && ResourceFootprint(
                description: second->Description,
                info: out var secondFootprint)
            && MaximumDepthDisjointVirtualRanges(
                a: first->Address,
                aBytes: firstFootprint.Size,
                b: second->Address,
                bBytes: secondFootprint.Size);
    }

    private static void ExecuteDecorationMaterialDraw(
        nint queue,
        DecorationAtlasDraw draw)
    {
        ValidateDecorationTargets(
            queue: queue,
            targets: draw.Targets);

        Span<byte> constants = stackalloc byte[DecorationAtlasCompiler.ConstantBytes];

        if (!TryReadAtlasSnapshot(
                draw: draw,
                constants: constants,
                materials: out var materials,
                materialBytes: out var materialBytes,
                reason: out var reason))
        {
            var detail = $"{GetDecorationPassName(pass: draw.Pass)} snapshot refused: {reason}.";

            if (TrySkipUnsubmittedGraphicsWork(
                    operation: "DecorationSnapshot",
                    reason: detail))
            {
                return;
            }

            throw new InvalidOperationException(message: detail);
        }

        try
        {
            var snapshot = materials.AsSpan(
                start: 0,
                length: materialBytes);

            CaptureAtlasSnapshot(
                pass: draw.Pass,
                constants: constants,
                materials: snapshot);

            Span<byte> upload = stackalloc byte[DecorationAtlasCompiler.UploadBytes];

            ExecuteAtlasSnapshot(
                queue: queue,
                draw: draw,
                constants: constants,
                materials: snapshot,
                upload: upload);
        }
        catch (AtlasInputUnavailable unavailable)
        {
            // Only emitted by input admission before the target draw is submitted.
            RefuseUnavailableProducer(
                family: "DecorationAtlasInput",
                reason: unavailable.Message);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(array: materials);
        }
    }

    private static void ValidateDecorationTargets(
        nint queue,
        ReadOnlySpan<ColorPassAttachment> targets)
    {
        if (queue == 0)
        {
            throw new InvalidOperationException(message: "Decoration submission requires a host queue.");
        }

        // Pairwise backing checks are bounded by the five guest color slots.
        for (var slot = 0; slot < targets.Length; slot++)
        {
            var target = targets[index: slot];

            if (target.Resource == 0)
            {
                continue;
            }

            if (!IsAtlasTargetCurrent(
                    target: target,
                    queue: queue))
            {
                throw new InvalidOperationException(
                    message: $"Decoration slot {slot} backing or writer queue changed.");
            }

            for (var earlierSlot = 0; earlierSlot < slot; earlierSlot++)
            {
                var earlier = targets[index: earlierSlot];

                if (earlier.Resource == 0)
                {
                    continue;
                }

                var first = (ResourceObject*)earlier.Resource;
                var second = (ResourceObject*)target.Resource;

                if (!AreDisjointAtlasAllocations(
                        first: first,
                        second: second))
                {
                    throw new InvalidOperationException(
                        message: $"Decoration slots {earlierSlot}/{slot} have overlapping virtual backing.");
                }

                if (!TryProveTextureTransferBacking(
                        source: first,
                        destination: second,
                        proof: out var _,
                        reason: out var reason))
                {
                    throw new InvalidOperationException(
                        message: $"Decoration slots {earlierSlot}/{slot} backing separation unproved: {reason}.");
                }
            }
        }
    }

    private static bool IsAtlasTargetCurrent(
        in ColorPassAttachment target,
        nint queue)
    {
        if (!IsResource(value: target.Resource))
        {
            return false;
        }

        var backing = (ResourceObject*)target.Resource;

        var writer = GetColorSubresourceWriter(
            value: target.Resource,
            subresource: target.Subresource);

        return backing->Generation == target.ResourceGeneration
            && backing->HostResource == target.Host
            && (writer == 0 || writer == queue)
            && !HasConflictingDiagnosticWriter(
                resource: target.Resource,
                subresource: target.Subresource,
                queue: queue);
    }

    private static void ExecuteAtlasSnapshot(
        nint queue,
        DecorationAtlasDraw draw,
        ReadOnlySpan<byte> constants,
        ReadOnlySpan<byte> materials,
        Span<byte> upload)
    {
        var readsBase = true;
        uint begin = 0;
        uint end;
        uint baseIndex;
        string reason;

        var blend = draw.Pass == DecorationMaterialPass.SparseBlend;
        var family = draw.Pass == DecorationMaterialPass.MaterialFamily;
        bool packed;

        if (family)
        {
            packed = DecorationPackedChannelsCompiler.TryPack(
                constants: constants,
                materials: materials,
                upload: upload,
                writableOutputs: draw.WritableOutputs,
                begin: out begin,
                end: out end,
                readsBase: out readsBase,
                reason: out reason);

            baseIndex = DecorationAtlasCompiler.Word(
                bytes: constants,
                offset: MaterialBaseOffset);
        }
        else if (blend)
        {
            packed = DecorationBlendCompiler.TryPack(
                constants: constants,
                materials: materials,
                upload: upload,
                layerCount: out end,
                baseColorIndex: out baseIndex,
                baseSecondaryIndex: out var _,
                reason: out reason);
        }
        else
        {
            packed = DecorationAtlasCompiler.TryPack(
                constants: constants,
                materials: materials,
                upload: upload,
                begin: out begin,
                end: out end,
                baseIndex: out baseIndex,
                readsBase: out readsBase,
                reason: out reason);
        }

        var passName = GetDecorationPassName(pass: draw.Pass);

        if (!packed)
        {
            RefuseUnavailableProducer(
                family: "DecorationAtlasInput",
                reason: $"{passName} material admission: {reason}.");

            return;
        }

        if (blend)
        {
            var extent = DecorationAtlasCompiler.Word(
                bytes: upload,
                offset: sizeof(uint));

            if (extent != draw.Viewport.Width || extent != draw.Viewport.Height)
            {
                throw new InvalidOperationException(
                    message: "Decoration blend constant extent differs from the selected output mip.");
            }

            // Material zero replaces both bases in the admitted packed-secondary pass.
            readsBase = false;
        }

        var descriptorCount =
            family
                ? DecorationPackedChannelsCompiler.DescriptorCount
                : DecorationAtlasCompiler.DescriptorCount;

        var inputs = new AtlasInput?[descriptorCount];
        var samplers = new D3D12_SAMPLER_DESC[inputs.Length];

        Array.Fill(
            array: samplers,
            value: AtlasPointSampler());

        var samplerTokens = new List<(ulong Handle, DescriptorToken Token)>();
        var cache = new Dictionary<uint, AtlasInput>();

        AtlasInput GetInput(
            uint index)
        {
            if (!cache.TryGetValue(
                    key: index,
                    value: out var input))
            {
                input = ResolveAtlasInput(
                    queue: queue,
                    draw: draw,
                    index: index);

                cache.Add(
                    key: index,
                    value: input);
            }

            return input;
        }

        void BindLayerTexture(
            uint texture,
            uint sampler,
            int slot)
        {
            inputs[slot] = GetInput(index: texture);

            if (!TryReadNativeSampler(
                    heaps: draw.Heaps,
                    index: sampler,
                    sampler: out samplers[slot],
                    handle: out var handle,
                    token: out var token))
            {
                throw new InvalidOperationException(message: $"{passName} sampler index {sampler} refused.");
            }

            samplerTokens.Add(item: (handle, token));
        }

        if (readsBase)
        {
            inputs[0] = GetInput(index: baseIndex);

            if (family)
            {
                for (var slot = 1; slot < GuestDecorationTargetCount; slot++)
                {
                    if ((draw.WritableOutputs & (1U << slot)) != 0)
                    {
                        var offset = MaterialBaseOffset + slot * MaterialBaseStride;

                        inputs[slot] = GetInput(
                            index: DecorationAtlasCompiler.Word(
                                bytes: constants,
                                offset: offset));
                    }
                }
            }
        }

        var firstLayerSlot = blend
            ? DecorationBlendCompiler.LayerDescriptorStart
            : 1;

        var compactBindings = family || blend
            ? new Dictionary<(uint Texture, uint Sampler), int>()
            : null;

        var compactStart = blend
            ? DecorationBlendCompiler.LayerDescriptorStart
            : DecorationPackedChannelsCompiler.LayerDescriptorStart;

        void RemapLayerTexture(
            Span<byte> layer,
            int textureOffset,
            int samplerOffset,
            Dictionary<(uint Texture, uint Sampler), int> bindings)
        {
            var key = (Texture: DecorationAtlasCompiler.Word(
                    bytes: layer,
                    offset: textureOffset),
                Sampler: DecorationAtlasCompiler.Word(
                    bytes: layer,
                    offset: samplerOffset));

            if (!bindings.TryGetValue(
                    key: key,
                    value: out var slot))
            {
                slot = compactStart + bindings.Count;

                if (slot >= inputs.Length)
                {
                    throw new InvalidOperationException(
                        message:
                        $"Decoration material mask 0x{draw.WritableOutputs:X} exceeded its texture/sampler budget.");
                }

                BindLayerTexture(
                    texture: key.Texture,
                    sampler: key.Sampler,
                    slot: slot);

                bindings.Add(
                    key: key,
                    value: slot);
            }

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: layer[textureOffset..],
                value: (uint)slot);
        }

        var atlas = draw.Pass == DecorationMaterialPass.Atlas;

        var retainedLayerCount = atlas || family
            ? DecorationAtlasCompiler.GetRetainedLayerCount(upload: upload)
            : checked((int)(end - begin));

        for (var layerIndex = 0; layerIndex < retainedLayerCount; layerIndex++)
        {
            var layer = upload.Slice(
                start: AtlasUploadHeaderBytes + layerIndex * DecorationAtlasCompiler.MaterialBytes,
                length: DecorationAtlasCompiler.MaterialBytes);

            if (blend && compactBindings is not null)
            {
                RemapLayerTexture(
                    layer: layer,
                    textureOffset: DecorationBlendCompiler.PrimaryTextureOffset,
                    samplerOffset: DecorationBlendCompiler.LayerSamplerOffset,
                    bindings: compactBindings);

                if (DecorationBlendCompiler.NeedsSecondaryTexture(layer: layer))
                {
                    RemapLayerTexture(
                        layer: layer,
                        textureOffset: DecorationBlendCompiler.SecondaryTextureOffset,
                        samplerOffset: DecorationBlendCompiler.LayerSamplerOffset,
                        bindings: compactBindings);
                }

                continue;
            }

            if (compactBindings is not null)
            {
                if (DecorationAtlasCompiler.IsUploadedMask(
                        upload: upload,
                        index: layerIndex))
                {
                    if (DecorationAtlasCompiler.NeedsUploadedTexture(
                            upload: upload,
                            index: layerIndex,
                            layer: layer))
                    {
                        RemapLayerTexture(
                            layer: layer,
                            textureOffset: DecorationPackedChannelsCompiler.GetLayerTextureOffset(logicalSlot: 0),
                            samplerOffset: DecorationPackedChannelsCompiler.GetLayerSamplerOffset(logicalSlot: 0),
                            bindings: compactBindings);
                    }

                    continue;
                }

                for (var logicalSlot = 0; logicalSlot < GuestDecorationTargetCount; logicalSlot++)
                {
                    if ((draw.WritableOutputs & (1U << logicalSlot)) != 0
                        && DecorationPackedChannelsCompiler.NeedsLayerTexture(
                            layer: layer,
                            logicalSlot: logicalSlot))
                    {
                        RemapLayerTexture(
                            layer: layer,
                            textureOffset: DecorationPackedChannelsCompiler.GetLayerTextureOffset(
                                logicalSlot: logicalSlot),
                            samplerOffset: DecorationPackedChannelsCompiler.GetLayerSamplerOffset(
                                logicalSlot: logicalSlot),
                            bindings: compactBindings);
                    }
                }

                continue;
            }

            if (atlas
                    ? DecorationAtlasCompiler.NeedsUploadedTexture(
                        upload: upload,
                        index: layerIndex,
                        layer: layer)
                    : DecorationAtlasCompiler.NeedsTexture(layer: layer))
            {
                BindLayerTexture(
                    texture: DecorationAtlasCompiler.Word(
                        bytes: layer,
                        offset: 0),
                    sampler: DecorationAtlasCompiler.Word(
                        bytes: layer,
                        offset: AtlasLayerSamplerOffset),
                    slot: firstLayerSlot + layerIndex);
            }
        }

        foreach (var source in cache.Values)
        {
            if (!IsTextureSourceCurrent(source: source.Source)
                || ((ResourceObject*)source.Source.Resource)->HostResource != source.Host)
            {
                throw new InvalidOperationException(message: "IRX-ATLAS input descriptor changed during preparation.");
            }
        }

        foreach ((var handle, var token) in samplerTokens)
        {
            if (!TryReadMappingRecord(
                    address: handle,
                    result: out DescriptorToken after)
                || after.Tag != token.Tag
                || after.Kind != token.Kind
                || after.Id != token.Id)
            {
                throw new InvalidOperationException(
                    message: "IRX-ATLAS sampler descriptor changed during preparation.");
            }
        }

        // A utility context is submitted only after the preceding guest segment has
        // completed. Keep its descriptors and upload alive until the completion fence.
        using var utility = AcquireUtilityContext(
            uploadBytes: (ulong)upload.Length,
            descriptorCount: (uint)descriptorCount);

        nint samplerHeap = 0;
        var feedbackCopies = new Dictionary<AtlasInput, nint>();
        ulong feedbackBytes = 0;

        try
        {
            if (!CreateIndexedUiHeap(
                    kind: 1,
                    count: (uint)descriptorCount,
                    heap: out samplerHeap))
            {
                throw new InvalidOperationException(message: "IRX-ATLAS host sampler heap allocation failed.");
            }

            MapPlanarColorUpload(
                host: utility.Upload,
                snapshot: upload);

            var views = (ID3D12DescriptorHeap*)utility.Heap;
            var filters = (ID3D12DescriptorHeap*)samplerHeap;
            var cpu = views->GetCPUDescriptorHandleForHeapStart();
            var filter = filters->GetCPUDescriptorHandleForHeapStart();
            var transitions = new HashSet<(nint Host, uint Mip)>();

            // Make feedback snapshots before transitioning any original SRV mips.
            foreach (var source in cache.Values)
            {
                if (!source.Feedback || feedbackCopies.ContainsKey(key: source))
                {
                    continue;
                }

                var description = ((ResourceObject*)source.Source.Resource)->Description;

                var scratch = RecordAtlasFeedbackSnapshot(
                    list: utility.List,
                    source: source.Host,
                    first: source.FirstMip,
                    count: source.MipCount,
                    width: description.Width,
                    height: description.Height,
                    bytes: ref feedbackBytes);

                feedbackCopies.Add(
                    key: source,
                    value: scratch);
            }

            for (var i = 0; i < inputs.Length; i++)
            {
                if (inputs[i] is { } input)
                {
                    if (input.Feedback)
                    {
                        var view = new D3D12_SHADER_RESOURCE_VIEW_DESC
                        {
                            Format = (DXGI_FORMAT)input.Format,
                            ViewDimension = (D3D12_SRV_DIMENSION)4,
                            Shader4ComponentMapping = input.Source.Description is { } raw
                                ? ReadDescriptorUInt32(
                                    bytes: raw,
                                    offset: 8)
                                : 5768U
                        };

                        view.Anonymous.Texture2D.MipLevels = input.MipCount;

                        _host->CreateShaderResourceView(
                            pResource: (ID3D12Resource*)feedbackCopies[key: input],
                            pDesc: &view,
                            DestDescriptor: cpu);
                    }
                    else
                    {
                        WriteHostTextureShaderView(
                            source: input.Source,
                            host: input.Host,
                            handle: cpu);
                    }

                    for (var mip = input.FirstMip; !input.Feedback && mip < input.FirstMip + input.MipCount; mip++)
                    {
                        if (transitions.Add(item: (input.Host, mip)))
                        {
                            TransitionHostResource(
                                list: utility.List,
                                resource: input.Host,
                                before: 0,
                                after: AtlasShaderRead,
                                subresource: mip);
                        }
                    }
                }
                else
                {
                    var empty = new D3D12_SHADER_RESOURCE_VIEW_DESC
                    {
                        Format = (DXGI_FORMAT)28, ViewDimension = (D3D12_SRV_DIMENSION)4, Shader4ComponentMapping = 5768
                    };

                    empty.Anonymous.Texture2D.MipLevels = 1;

                    _host->CreateShaderResourceView(
                        pResource: null,
                        pDesc: &empty,
                        DestDescriptor: cpu);
                }

                var sampler = samplers[i];

                _host->CreateSampler(
                    pDesc: &sampler,
                    DestDescriptor: filter);

                cpu.ptr += _host->GetDescriptorHandleIncrementSize(DescriptorHeapType: 0);

                filter.ptr += _host->GetDescriptorHandleIncrementSize(
                    DescriptorHeapType: (D3D12_DESCRIPTOR_HEAP_TYPE)1);
            }

            RecordDecorationMaterialDraw(
                utility: utility,
                filters: filters,
                attachments: draw.Targets,
                viewport: draw.Viewport,
                scissor: draw.Scissor,
                pass: draw.Pass,
                familyMask: draw.WritableOutputs);

            foreach ((var host, var mip) in transitions)
            {
                TransitionHostResource(
                    list: utility.List,
                    resource: host,
                    before: AtlasShaderRead,
                    after: 0,
                    subresource: mip);
            }

            utility.SubmitAndWait(queue: queue);

            CheckHostResult(
                resultCode: _host->GetDeviceRemovedReason(),
                operation: "decoration atlas device status");

            var diagnostic = false;

            foreach (var input in cache.Values)
            {
                diagnostic |= input.Diagnostic;
            }

            lock (TextureSubresourceWriterGate)
            {
                foreach (var target in draw.Targets)
                {
                    if (target.Resource == 0)
                    {
                        continue;
                    }

                    if (diagnostic)
                    {
                        MarkDecorationDiagnosticWrite(
                            queue: queue,
                            resource: target.Resource,
                            subresource: target.Subresource);
                    }
                    else
                    {
                        PublishCompleteColorMip(
                            queue: queue,
                            resource: target.Resource,
                            mip: target.Subresource);
                    }
                }
            }

            Interlocked.Increment(location: ref _draws);

            var completed = draw.Pass switch
            {
                DecorationMaterialPass.Atlas => Interlocked.Increment(location: ref _atlasCompleted),
                DecorationMaterialPass.SparseBlend => Interlocked.Increment(location: ref _decorationBlendCompleted),
                DecorationMaterialPass.ColorAndNormal =>
                    Interlocked.Increment(location: ref _decorationNormalCompleted),
                DecorationMaterialPass.MaterialFamily =>
                    Interlocked.Increment(location: ref _decorationFamilyCompleted),
                var _ => throw new ArgumentOutOfRangeException(paramName: nameof(draw))
            };

            if (completed <= 8 || (completed & (completed - 1)) == 0)
            {
                Console.Error.WriteLine(
                    value: $"[graphics] {passName} GPU COMPLETED: "
                    + $"count={completed}; writeMask=0x{draw.WritableOutputs:X}; "
                    + $"mip={draw.Targets[0].Subresource}; layers={begin}..{end}; "
                    + $"baseRead={readsBase}; uniqueTextures={cache.Count}; diagnostic={diagnostic}.");
            }
        }
        finally
        {
            foreach (var scratch in feedbackCopies.Values)
            {
                ReleaseHostObject(value: scratch);
            }

            ReleaseHostObject(value: samplerHeap);
        }
    }

    // Snapshot only already initialized, same-queue mips. RGBA8 family copies
    // are byte preserving; no simultaneous read/write of the target mip.
    private static nint RecordAtlasFeedbackSnapshot(
        nint list,
        nint source,
        uint first,
        uint count,
        ulong width,
        uint height,
        ref ulong bytes)
    {
        const ulong budget = 64UL * 1024 * 1024;

        if (count is 0 or > 16 || first >= 16 || count > 16 - first || width is 0 or > 16384 || height is 0 or > 16384)
        {
            throw new InvalidOperationException(message: "IRX-ATLAS feedback snapshot extent refused.");
        }

        var w = Math.Max(
            val1: 1U,
            val2: (uint)(width >> (int)first));

        var h = Math.Max(
            val1: 1U,
            val2: height >> (int)first);

        ulong charge = 0;

        for (var mip = 0U; mip < count; mip++)
        {
            charge += (ulong)Math.Max(
                    val1: 1U,
                    val2: w >> (int)mip)
                * Math.Max(
                    val1: 1U,
                    val2: h >> (int)mip)
                * 4;
        }

        if (charge > budget || bytes > budget - charge)
        {
            throw new InvalidOperationException(message: "IRX-ATLAS feedback snapshot budget exceeded.");
        }

        var description = RasterTexture(
            width: (int)w,
            height: (int)h,
            flags: 0);

        description.Format = 27; // RGBA8 typeless: preserve linear/sRGB SRV interpretation.
        description.MipLevels = (ushort)count;
        nint scratch = 0;

        try
        {
            CheckHostResult(
                resultCode: CreateHostResource(
                    description: description,
                    heapKind: 1,
                    state: 0,
                    output: &scratch),
                operation: "atlas feedback snapshot");

            RequireHostObject(
                value: scratch,
                name: "atlas feedback snapshot");

            TransitionHostResource(
                list: list,
                resource: scratch,
                before: 0,
                after: CopyDestination);

            for (var mip = 0U; mip < count; mip++)
            {
                TransitionHostResource(
                    list: list,
                    resource: source,
                    before: 0,
                    after: CopySource,
                    subresource: first + mip);

                RecordGpuTextureSubresourceCopy(
                    list: (ID3D12GraphicsCommandList*)list,
                    destination: scratch,
                    source: source,
                    subresources: new GpuTextureSubresourceCopy(
                        Source: first + mip,
                        Destination: mip));

                TransitionHostResource(
                    list: list,
                    resource: source,
                    before: CopySource,
                    after: 0,
                    subresource: first + mip);
            }

            TransitionHostResource(
                list: list,
                resource: scratch,
                before: CopyDestination,
                after: AtlasShaderRead);

            bytes += charge;
            var result = scratch;
            scratch = 0;

            return result;
        }
        finally
        {
            ReleaseHostObject(value: scratch);
        }
    }

    private static D3D12_SAMPLER_DESC AtlasPointSampler()
    {
        // Exact static s15, space1 in the captured root: point, wrap, LOD 0..12.
        return new D3D12_SAMPLER_DESC
        {
            Filter = 0, AddressU = (D3D12_TEXTURE_ADDRESS_MODE)1, AddressV = (D3D12_TEXTURE_ADDRESS_MODE)1,
            AddressW = (D3D12_TEXTURE_ADDRESS_MODE)1, MaxAnisotropy = 1, ComparisonFunc = (D3D12_COMPARISON_FUNC)1,
            MaxLOD = 12
        };
    }

    private static void RecordAtlasDraw(
        UtilityContext utility,
        ID3D12DescriptorHeap* filters,
        nint target,
        nuint descriptor,
        uint mip,
        D3D12_VIEWPORT viewport,
        RECT scissor)
    {
        ReadOnlySpan<ColorPassAttachment> attachments =
        [
            new(
                Resource: 0,
                Host: target,
                Descriptor: descriptor,
                Subresource: mip,
                CoversResource: false)
        ];

        RecordDecorationMaterialDraw(
            utility: utility,
            filters: filters,
            attachments: attachments,
            viewport: viewport,
            scissor: scissor,
            pass: DecorationMaterialPass.Atlas);
    }

    private static void RecordDecorationMaterialDraw(
        UtilityContext utility,
        ID3D12DescriptorHeap* filters,
        ReadOnlySpan<ColorPassAttachment> attachments,
        D3D12_VIEWPORT viewport,
        RECT scissor,
        DecorationMaterialPass pass,
        byte familyMask = 0)
    {
        var pipeline = GetDecorationMaterialPipeline(
            pass: pass,
            familyMask: familyMask);

        var views = (ID3D12DescriptorHeap*)utility.Heap;
        var commands = (ID3D12GraphicsCommandList*)utility.List;
        var heaps = stackalloc nint[2] { (nint)views, (nint)filters };

        commands->SetDescriptorHeaps(
            NumDescriptorHeaps: 2,
            ppDescriptorHeaps: (ID3D12DescriptorHeap**)heaps);

        commands->SetGraphicsRootSignature(pRootSignature: (ID3D12RootSignature*)pipeline.Root);
        commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)pipeline.Pipeline);

        commands->SetGraphicsRootDescriptorTable(
            RootParameterIndex: 0,
            BaseDescriptor: views->GetGPUDescriptorHandleForHeapStart());

        commands->SetGraphicsRootDescriptorTable(
            RootParameterIndex: 1,
            BaseDescriptor: filters->GetGPUDescriptorHandleForHeapStart());

        var materialAddress = ((ID3D12Resource*)utility.Upload)->GetGPUVirtualAddress();

        if (pass is DecorationMaterialPass.ColorAndNormal or DecorationMaterialPass.MaterialFamily)
        {
            // The packer bounds all material byte offsets before the raw SRV is bound.
            commands->SetGraphicsRootShaderResourceView(
                RootParameterIndex: 2,
                BufferLocation: materialAddress);
        }
        else
        {
            commands->SetGraphicsRootConstantBufferView(
                RootParameterIndex: 2,
                BufferLocation: materialAddress);
        }

        commands->IASetPrimitiveTopology(PrimitiveTopology: (D3D_PRIMITIVE_TOPOLOGY)4);

        commands->RSSetViewports(
            NumViewports: 1,
            pViewports: &viewport);

        commands->RSSetScissorRects(
            NumRects: 1,
            pRects: &scissor);

        BindColorPassAttachments(
            list: utility.List,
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

        foreach (var attachment in attachments)
        {
            if (attachment.Host != 0)
            {
                TransitionHostResource(
                    list: utility.List,
                    resource: attachment.Host,
                    before: ColorPassTargetState,
                    after: 0,
                    subresource: attachment.Subresource);
            }
        }
    }

    private static (nint Root, nint Pipeline) CreateAtlasPipeline()
    {
        return CreateDecorationMaterialPipeline(
            pixelSource: DecorationAtlasCompiler.PixelSource,
            pass: DecorationMaterialPass.Atlas);
    }

    private static (nint Root, nint Pipeline) CreateDecorationMaterialPipeline(
        string pixelSource,
        DecorationMaterialPass pass,
        byte familyMask = 0)
    {
        var writableSlots = GetDecorationWritableSlots(
            pass: pass,
            familyMask: familyMask);

        var family = pass == DecorationMaterialPass.MaterialFamily;

        var descriptorCount = family
            ? DecorationPackedChannelsCompiler.DescriptorCount
            : DecorationAtlasCompiler.DescriptorCount;

        if (_host == null)
        {
            return default((nint Root, nint Pipeline));
        }

        if (family)
        {
            var features = default(D3D12_FEATURE_DATA_D3D12_OPTIONS);

            if (_host->CheckFeatureSupport(
                    Feature: D3D12_FEATURE.D3D12_FEATURE_D3D12_OPTIONS,
                    pFeatureSupportData: &features,
                    FeatureSupportDataSize: (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS))
                < 0
                || features.ResourceBindingTier < D3D12_RESOURCE_BINDING_TIER.D3D12_RESOURCE_BINDING_TIER_2)
            {
                Console.Error.WriteLine(
                    value: "[graphics] Decoration material family requires resource binding tier 2 or higher.");

                return default((nint Root, nint Pipeline));
            }
        }

        var vertex = CompileHostShader(
            source: DecorationAtlasCompiler.VertexSource,
            profile: "vs_5_1",
            report: Console.Error);

        var pixel = CompileHostShader(
            source: pixelSource,
            profile: "ps_5_1",
            report: Console.Error);

        if (vertex == null || pixel == null)
        {
            return default((nint Root, nint Pipeline));
        }

        var ranges = stackalloc D3D12_DESCRIPTOR_RANGE1[2];
        var parameters = stackalloc D3D12_ROOT_PARAMETER1[3];

        for (var i = 0; i < 2; i++)
        {
            ranges[i] = new D3D12_DESCRIPTOR_RANGE1
            {
                RangeType = (D3D12_DESCRIPTOR_RANGE_TYPE)(i == 0
                    ? 0
                    : 3),
                NumDescriptors = (uint)descriptorCount
            };

            parameters[i] = new D3D12_ROOT_PARAMETER1 { ShaderVisibility = (D3D12_SHADER_VISIBILITY)5 };

            parameters[i].Anonymous.DescriptorTable = new D3D12_ROOT_DESCRIPTOR_TABLE1
                { NumDescriptorRanges = 1, pDescriptorRanges = &ranges[i] };
        }

        var recordsAsBuffer = pass is DecorationMaterialPass.ColorAndNormal or DecorationMaterialPass.MaterialFamily;

        parameters[2] = new D3D12_ROOT_PARAMETER1
        {
            ParameterType = recordsAsBuffer
                ? D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_SRV
                : D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL
        };

        parameters[2].Anonymous.Descriptor = new D3D12_ROOT_DESCRIPTOR1
        {
            ShaderRegister = recordsAsBuffer
                ? (uint)descriptorCount
                : 0U
        };

        var signature = new D3D12_VERSIONED_ROOT_SIGNATURE_DESC { Version = (D3D_ROOT_SIGNATURE_VERSION)2 };
        signature.Anonymous.Desc_1_1 = new D3D12_ROOT_SIGNATURE_DESC1 { NumParameters = 3, pParameters = parameters };
        nint blob = 0, errors = 0;
        void* root = null;
        void* pipeline = null;

        try
        {
            CheckHostResult(
                resultCode: SerializeWorkbenchRoot(
                    description: &signature,
                    blob: &blob,
                    errors: &errors),
                operation: "IRX-ATLAS root serialization");

            RequireHostObject(
                value: blob,
                name: "IRX-ATLAS root blob");

            var rootBytes = ReadShaderBlob(
                blob: blob,
                limit: MaximumRootSignatureBytes);

            var rootId = RootSignatureId;

            fixed (byte* bytes = rootBytes)
            {
                CheckHostResult(
                    resultCode: CreateWorkbenchRootSignature(
                        nodes: 0,
                        data: bytes,
                        size: (nuint)rootBytes.Length,
                        iid: &rootId,
                        root: &root),
                    operation: "IRX-ATLAS native root");
            }

            RequireHostObject(
                value: (nint)root,
                name: "IRX-ATLAS native root");

            fixed (byte* v = vertex)
            {
                fixed (byte* p = pixel)
                {
                    var state = CreateEntityMaskHostState(root: (ID3D12RootSignature*)root);
                    state.VS = new D3D12_SHADER_BYTECODE { pShaderBytecode = v, BytecodeLength = (nuint)vertex.Length };
                    state.PS = new D3D12_SHADER_BYTECODE { pShaderBytecode = p, BytecodeLength = (nuint)pixel.Length };
                    state.DSVFormat = 0;
                    state.DepthStencilState.DepthEnable = false;
                    state.DepthStencilState.DepthWriteMask = 0;
                    state.DepthStencilState.StencilEnable = false;
                    state.NumRenderTargets = (uint)BitOperations.Log2(value: writableSlots) + 1;
                    var active = state.BlendState.RenderTarget[0];
                    var hole = active;
                    hole.RenderTargetWriteMask = 0;

                    for (var slot = 0; slot < D3D12.D3D12_SIMULTANEOUS_RENDER_TARGET_COUNT; slot++)
                    {
                        state.RTVFormats[slot] = slot == 0
                            ? (DXGI_FORMAT)AtlasFormat
                            : slot < state.NumRenderTargets
                                ? DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM
                                : DXGI_FORMAT.DXGI_FORMAT_UNKNOWN;

                        state.BlendState.RenderTarget[slot] = (writableSlots & (1U << slot)) != 0
                            ? active
                            : hole;
                    }

                    state.BlendState.IndependentBlendEnable = state.NumRenderTargets > 1;
                    var id = PipelineId;

                    CheckHostResult(
                        resultCode: CreateWorkbenchGraphicsPipeline(
                            description: &state,
                            iid: &id,
                            pipeline: &pipeline),
                        operation: "IRX-ATLAS host PSO");
                }
            }

            RequireHostObject(
                value: (nint)pipeline,
                name: "IRX-ATLAS host PSO");

            var result = ((nint)root, (nint)pipeline);
            root = pipeline = null;

            Console.Error.WriteLine(
                value: $"[graphics] Decoration material host PSO created: writeMask=0x{writableSlots:X}.");

            return result;
        }
        finally
        {
            ReleaseHostObject(value: (nint)root);
            ReleaseHostObject(value: (nint)pipeline);
            ReleaseHostObject(value: blob);
            ReleaseHostObject(value: errors);
        }
    }

    private sealed class AtlasInputUnavailable(
        string reason) : Exception(message: reason)
    {
    }

    private sealed record AtlasInput(
        TextureSource Source,
        nint Host,
        uint FirstMip,
        uint MipCount,
        uint Format,
        bool Feedback,
        bool Diagnostic);
}
