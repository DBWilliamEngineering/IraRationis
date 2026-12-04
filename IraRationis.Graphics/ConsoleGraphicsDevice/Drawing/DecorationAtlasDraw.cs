// SPDX-License-Identifier: GPL-3.0-or-later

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
    private static readonly Lazy<(nint Root, nint Pipeline)> AtlasPipeline = new(CreateAtlasPipeline);
    private static readonly Lazy<(nint Root, nint Pipeline)> DecorationBlendPipeline =
        new(() => CreateDecorationMaterialPipeline(DecorationBlendCompiler.PixelSource,
            DecorationMaterialPass.SparseBlend));
    private static readonly Lazy<(nint Root, nint Pipeline)> DecorationNormalPipeline =
        new(() => CreateDecorationMaterialPipeline(DecorationNormalCompiler.PixelSource,
            DecorationMaterialPass.ColorAndNormal));
    private static readonly Lazy<(nint Root, nint Pipeline)>[] DecorationFamilyPipelines =
        CreateDecorationFamilyPipelines();
    private static long _atlasCompleted;
    private static long _decorationBlendCompleted;
    private static long _decorationNormalCompleted;
    private static long _decorationFamilyCompleted;
    private static readonly Lock AtlasBindingGate = new();
    // A verified family member has one identity per output mask. Never reuse
    // another member's decoded native binding coordinates by pass alone.
    private const int FamilyBindingPlanStart = (int)DecorationMaterialPass.MaterialFamily;
    private const int FamilyBindingPlanCount = (DecorationMaterialFamily.MaximumOutputMask >> 1) + 1;
    private static readonly DecorationBindingPlan?[] AtlasBindingPlans =
        new DecorationBindingPlan?[FamilyBindingPlanStart + FamilyBindingPlanCount];
    private static readonly int[] AtlasSnapshotCounts = new int[FamilyBindingPlanStart + 1];

    private static uint GetDecorationWritableSlots(DecorationMaterialPass pass, byte familyMask = 0)
    {
        return pass switch
        {
            DecorationMaterialPass.Atlas => AtlasWritableSlots,
            DecorationMaterialPass.SparseBlend => SparseBlendWritableSlots,
            DecorationMaterialPass.ColorAndNormal => ColorAndNormalWritableSlots,
            DecorationMaterialPass.MaterialFamily => familyMask,
            _ => throw new ArgumentOutOfRangeException(nameof(pass))
        };
    }

    private static (nint Root, nint Pipeline) GetDecorationMaterialPipeline(DecorationMaterialPass pass,
        byte familyMask = 0)
    {
        return pass switch
        {
            DecorationMaterialPass.Atlas => AtlasPipeline.Value,
            DecorationMaterialPass.SparseBlend => DecorationBlendPipeline.Value,
            DecorationMaterialPass.ColorAndNormal => DecorationNormalPipeline.Value,
            DecorationMaterialPass.MaterialFamily => DecorationFamilyPipelines[familyMask >> 1].Value,
            _ => throw new ArgumentOutOfRangeException(nameof(pass))
        };
    }

    private static string GetDecorationPassName(DecorationMaterialPass pass)
    {
        return pass switch
        {
            DecorationMaterialPass.Atlas => "IRX-ATLAS",
            DecorationMaterialPass.SparseBlend => "Decoration blend",
            DecorationMaterialPass.ColorAndNormal => "Decoration color/normal",
            DecorationMaterialPass.MaterialFamily => "Decoration material family",
            _ => throw new ArgumentOutOfRangeException(nameof(pass))
        };
    }

    private static bool HasAtlasState(GraphicsPipelineMetadata metadata, DecorationMaterialPass pass)
    {
        if (!metadata.IsStream || !metadata.CompleteStream || metadata.State.Count != 8 ||
            metadata.State.Select(static s => s.Kind).Distinct().Count() != 8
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
            _ => throw new ArgumentOutOfRangeException(nameof(pass))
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
                _ => null
            };

            if (!PipelineStateIdentity.Matches(record.Kind, record.Bytes, expected))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryRecordDecorationMaterialDraw(nint self, RecordedCommandState state, uint vertices,
        uint instances, uint first, uint firstInstance)
    {
        GraphicsPipelineMetadata? metadata;

        lock (PipelineGate)
        {
            _ = GraphicsPipelines.TryGetValue(state.Pipeline, out metadata);
        }

        if (metadata == null || metadata.Shaders.Count != 2 ||
            !metadata.Shaders.Any(static s => s.Stage == 1 && s.Hash == DecorationAtlasCompiler.VertexHash))
        {
            return false;
        }

        var pixel = metadata.Shaders.SingleOrDefault(static shader => shader.Stage == 2);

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
            && !TryReadDecorationFamilyMask(metadata, pixel, out familyMask))
        {
            return false;
        }

        if (_host == null || Host(self) == 0 || *(uint*)(self + 0x10) != 0 || !HasAtlasState(metadata, pass) ||
            metadata.Root == 0 || metadata.Root != state.Graphics.Signature || !IsRootSignature(metadata.Root) ||
            Convert.ToHexString(SHA256.HashData(RootSignatureBlob(metadata.Root))) != AtlasRootHash ||
            state.Topology != 4 || vertices != 3 || instances != 1 || first != 0 || firstInstance != 0 ||
            state.Targets.Length != GuestDecorationTargetCount || state.Depth.HasValue || state.Vertices.Count != 0 ||
            state.Viewports is not [var viewport] || state.Scissors is not [var scissor] ||
            viewport.TopLeftX != 0 || viewport.TopLeftY != 0 || viewport.MinDepth != 0 || viewport.MaxDepth != 1 ||
            !float.IsFinite(viewport.Width) || !float.IsFinite(viewport.Height) ||
            viewport.Width is < 1 or > 16384 || viewport.Height is < 1 or > 16384 ||
            viewport.Width != MathF.Truncate(viewport.Width) || viewport.Height != MathF.Truncate(viewport.Height) ||
            scissor.left != 0 || scissor.top != 0 || scissor.right != (int)viewport.Width
            || scissor.bottom != (int)viewport.Height ||
            state.MemoryBoundaries.Count >= MaximumMemoryOperations || state.HostViews.Count >= MaximumCommandHostViews)
        {
            return RejectAtlas("fixed pipeline, root, full mip coverage or draw arguments differ");
        }

        if (!TryGetAtlasBindingPlan(pixel, pass, familyMask, out var bindingPlan) || bindingPlan == null ||
            !state.Graphics.Tables.TryGetValue(bindingPlan.Slot, out var table) ||
            bindingPlan.MaterialOffset > ulong.MaxValue - table || bindingPlan.ConstantOffset > ulong.MaxValue - table)
        {
            return RejectAtlas("native shader binding plan");
        }

        var heaps = state.Heaps.ToArray();
        var materialHandle = table + bindingPlan.MaterialOffset;
        var constantHandle = table + bindingPlan.ConstantOffset;

        // Console root tables carry raw guest addresses, whereas the direct-indexed
        // resource/sampler arrays use the separately bound heaps. Do not force root
        // tables to belong to that global heap; validate their real tokens at submit.
        if (materialHandle == 0 || constantHandle == 0 || (materialHandle & 31) != 0 ||
            (constantHandle & 31) != 0 || materialHandle > (ulong)nint.MaxValue - 32 ||
            constantHandle > (ulong)nint.MaxValue - 32)
        {
            return RejectAtlas("native root table address alignment or extent");
        }

        ReadOnlySpan<DXGI_FORMAT> formats =
        [
            DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM_SRGB, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
            DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
            DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM
        ];
        var writableSlots = GetDecorationWritableSlots(pass, familyMask);
        var targetCount = BitOperations.Log2(writableSlots) + 1;
        var targets = new ColorPassAttachment[targetCount];

        if (!TryResolveColorPassAttachments(self, state.Targets.AsSpan(0, targetCount), formats[..targetCount],
                (ulong)viewport.Width, (uint)viewport.Height, 0, 0, targets, true,
                writableSlots))
        {
            return RejectAtlas("RTV0 mip view or extent");
        }

        foreach (var target in targets)
        {
            if (target.Resource != 0
                && (!SupportsColorSubresourceTracking(((ResourceObject*)target.Resource)->Description) ||
                    ((ResourceObject*)target.Resource)->Description.DepthOrArraySize != 1))
            {
                return RejectAtlas("decoration output requires a single-slice tracked mip texture");
            }
        }

        if (GetDecorationMaterialPipeline(pass, familyMask).Pipeline == 0)
        {
            return RejectAtlas("host shader compilation or PSO creation");
        }

        foreach (var heap in heaps)
        {
            state.RetainObject(heap);
        }

        var draw = new DecorationAtlasDraw(state, heaps, materialHandle, constantHandle, targets, viewport, scissor,
            pass, (byte)writableSlots);
        SealMemoryBoundary(self, state, null, null, new DeferredCopy(0, 0, 0, DecorationAtlas: draw));
        var passName = GetDecorationPassName(pass);

        TraceGraphicsSuccess($"[graphics] {passName}: RECORDED mip={targets[0].Subresource}; " +
                             $"writeMask=0x{writableSlots:X}; generation={targets[0].ResourceGeneration}.");

        return true;
    }

    private static bool TryReadDecorationFamilyMask(GraphicsPipelineMetadata metadata, PipelineShader pixel,
        out byte mask)
    {
        mask = 0;

        if (metadata.State.FirstOrDefault(static record => record.Kind == 8) is not { } blend ||
            metadata.State.FirstOrDefault(static record => record.Kind == 15) is not { } formats)
        {
            return false;
        }

        try
        {
            if (ShaderContainer.Parse(pixel.Container.Bytes).Part("OSG1") is not { } outputs ||
                !SparseColorOutputLayout.TryRead(outputs.Data.Span, blend.Bytes, formats.Bytes, out var layout,
                    true) ||
                layout.BoundSlots != GuestDecorationTargetCount || layout.ShaderOutputs != layout.WritableOutputs ||
                !DecorationMaterialFamily.MatchesVerifiedProgram(pixel.Hash, layout.WritableOutputs))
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
            variants[index] = new Lazy<(nint Root, nint Pipeline)>(() => CreateDecorationMaterialPipeline(
                DecorationPackedChannelsCompiler.CreatePixelSource(mask), DecorationMaterialPass.MaterialFamily, mask));
        }

        return variants;
    }

    private static bool TryGetAtlasBindingPlan(PipelineShader pixel, DecorationMaterialPass pass,
        byte familyMask, out DecorationBindingPlan? plan)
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
                if (!TryDecodeDecorationBindingPlan(ShaderContainer.Parse(pixel.Container.Bytes), out plan))
                {
                    return false;
                }

                AtlasBindingPlans[index] = plan;

                return true;
            }
            catch (InvalidDataException exception)
            {
                return RejectAtlas(exception.Message);
            }
        }
    }

    private static bool TryDecodeDecorationBindingPlan(ShaderContainer container, out DecorationBindingPlan? plan)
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
        var programs = NativeProgramReader.Read(container);

        if (programs.Count != 1)
        {
            return false;
        }

        var bindings = NativeBindingMetadata.ReadArchiveResources(programs[0].UsedResources);

        if (!NativeBindingMetadata.TryFindUnique(bindings, materialKind, materialRegister, tableResource,
                out var material) ||
            !NativeBindingMetadata.TryFindUnique(bindings, constantKind, constantRegister, tableResource,
                out var constant) ||
            !NativeBindingMetadata.TryFindUnique(bindings, directHeapKind, heapRegister, directHeapResource, out _) ||
            material.ShapeOrStride != DecorationAtlasCompiler.MaterialBytes ||
            material.DescriptorDwords != descriptorDwords || constant.DescriptorDwords != descriptorDwords ||
            material.Slot != constant.Slot || material.UserData != constant.UserData ||
            !material.TryGetTableByteOffset(out var materialOffset)
            || !constant.TryGetTableByteOffset(out var constantOffset))
        {
            return false;
        }

        plan = new DecorationBindingPlan(material.Slot, materialOffset, constantOffset);

        return true;
    }

    private static bool RejectAtlas(string reason)
    {
        Console.Error.WriteLine($"[graphics] IRX-ATLAS refused: {reason}.");

        return false;
    }

    private static bool TryReadAtlasSnapshot(DecorationAtlasDraw draw, Span<byte> constants, out byte[] materials,
        out int materialBytes, out string reason)
    {
        materials = [];
        materialBytes = 0;
        reason = "unavailable material or constant descriptor";

        if (!TryReadMappingRecord(draw.MaterialHandle, out DescriptorToken token) ||
            !TryDescribeMeshPlacedBuffer(draw.MaterialHandle, false, out var buffer) ||
            !TryReadConstantDescriptor(draw.ConstantsHandle, constants.Length, out var cbv) ||
            cbv.Size != constants.Length || buffer.Length > MeshInputLimit || buffer.Length <= 0 ||
            buffer.Address > ulong.MaxValue - (uint)buffer.Length)
        {
            return false;
        }

        // Snapshot only CPU-readable data after the preceding segment's fence. Do not
        // read a known GPU-writable range as if the CPU owned its latest contents.
        var rented = ArrayPool<byte>.Shared.Rent(buffer.Length);

        try
        {
            lock (GpuWritableBackingGate)
            {
                if (_gpuWritableBackingHistoryIncomplete ||
                    HasGpuWritableBackingOverlap(buffer.Address, (ulong)buffer.Length) ||
                    HasGpuWritableBackingOverlap(cbv.Address, (ulong)constants.Length))
                {
                    reason = "CPU ownership could not be proved for the material or constants";

                    return false;
                }

                if (!TryReadGuestMemory(buffer.Address, rented.AsSpan(0, buffer.Length)) ||
                    !TryReadGuestMemory(cbv.Address, constants))
                {
                    reason = "material or constant bytes were unreadable";

                    return false;
                }
            }

            if (!TryReadMappingRecord(draw.MaterialHandle, out DescriptorToken after) || after.Tag != token.Tag ||
                after.Kind != token.Kind || after.Id != token.Id ||
                !TryReadConstantDescriptor(draw.ConstantsHandle, constants.Length, out var next) ||
                !MatchesConstantDescriptor(cbv, next))
            {
                reason = "material or constant descriptor changed during the snapshot";

                return false;
            }

            materials = rented;
            materialBytes = buffer.Length;
            reason = "";

            return true;
        }
        finally
        {
            if (materials.Length == 0)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    private static void CaptureAtlasSnapshot(DecorationMaterialPass pass, ReadOnlySpan<byte> constants,
        ReadOnlySpan<byte> materials)
    {
        var directory = Environment.GetEnvironmentVariable("IRX_DRAW_CAPTURE_DIR");

        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        var count = Interlocked.Increment(ref AtlasSnapshotCounts[(int)pass]);

        if (count > 8)
        {
            return;
        }

        try
        {
            var path = Path.Combine(directory, $"atlas-{pass}-{count:D2}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(path);
            File.WriteAllBytes(Path.Combine(path, "constants.bin"), constants.ToArray());
            File.WriteAllBytes(Path.Combine(path, "materials.bin"), materials.ToArray());
            Console.Error.WriteLine($"[graphics] IRX-ATLAS submission snapshot: {path}; bytes={materials.Length}.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"[graphics] IRX-ATLAS optional capture failed: {exception.Message}.");
        }
    }

    private static AtlasInput ResolveAtlasInput(nint queue, DecorationAtlasDraw draw, uint index)
    {
        if (!TryNativeHeapAddress(draw.Heaps, 0, index, out var handle) ||
            !TryGetTextureSource(draw.State, handle, out var source) || source == null ||
            !TryGetTextureView(source, out var format) || !SupportsHostTextureAccess(format,
                D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_SAMPLE))
        {
            throw new InvalidOperationException(
                $"IRX-ATLAS texture index {index} is not a supported live Texture2D SRV.");
        }

        draw.State.RetainObject(source.Resource);

        if (MaterializeHostResource(source.Resource, out var host) < 0 || host == 0 || !IsTextureSourceCurrent(source))
        {
            throw new InvalidOperationException($"IRX-ATLAS texture {index} materialization or generation changed.");
        }

        var resource = (ResourceObject*)source.Resource;
        var firstMip = source.Description is { } view ? ReadDescriptorUInt32(view, 16) : 0U;
        var count = source.Description is { } viewBytes ? ReadDescriptorUInt32(viewBytes, 20) : uint.MaxValue;
        count = count == uint.MaxValue ? resource->Description.MipLevels - firstMip : count;

        if (count == 0 || firstMip >= resource->Description.MipLevels
                       || count > resource->Description.MipLevels - firstMip)
        {
            throw new InvalidOperationException("IRX-ATLAS texture mip range invalid.");
        }

        var feedback = false;

        foreach (var target in draw.Targets)
        {
            if (target.Resource != 0 && host == target.Host && target.Subresource >= firstMip &&
                target.Subresource - firstMip < count)
            {
                feedback = true;

                break;
            }
        }

        if (feedback && (format is not (28 or 29) || (source.Description is { } feedbackView &&
                                                      ReadDescriptorUInt32(feedbackView, 28) != 0)))
        {
            throw new InvalidOperationException("IRX-ATLAS feedback view requires RGBA8 and zero resource LOD clamp.");
        }

        var readiness = GetSampledTextureReadiness(new PlanarColorTextureBinding(source, host), queue);
        var diagnostic = false;

        if (readiness == SampledTextureReadiness.Diagnostic && AllowDecorationDiagnostics)
        {
            for (var mip = firstMip; mip < firstMip + count; mip++)
            {
                if (!TryReadDecorationProducer(source.Resource, mip, queue, out var diagnosticMip))
                {
                    throw new InvalidOperationException(
                        $"IRX-ATLAS diagnostic input mip {mip} has no ordered producer.");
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

            if (!AreDisjointAtlasAllocations(resource, output))
            {
                throw new InvalidOperationException(
                    "Decoration source/output backing overlaps or has an unknown extent.");
            }

            if (gpuInput && !TryProveTextureTransferBacking(resource, output, out _, out var why))
            {
                throw new InvalidOperationException($"Decoration GPU source backing separation unproved: {why}.");
            }
        }

        if (!gpuInput)
        {
            if (readiness != SampledTextureReadiness.Missing || (resource->Description.Flags & 7U) != 0)
            {
                throw new InvalidOperationException($"IRX-ATLAS texture {index} not ready: {readiness}.");
            }

            if (!ResourceFootprint(resource->Description, out var extent))
            {
                throw new InvalidOperationException("IRX-ATLAS CPU source footprint unavailable.");
            }

            bool historyIncomplete, historyOverlap, knownRange;
            (ulong Start, ulong End) conflictingRange;

            lock (GpuWritableBackingGate)
            {
                historyIncomplete = _gpuWritableBackingHistoryIncomplete;
                historyOverlap = HasGpuWritableBackingOverlap(resource->Address, extent.Size);
                knownRange = GpuWritableBackings.TryGetOverlap(resource->Address, extent.Size, out conflictingRange);
            }

            var binding = new PlanarColorTextureBinding(source, host);

            if (historyIncomplete || historyOverlap)
            {
                // Do not hold the authority lock while capturing mappings or writing evidence.
                var overlap = knownRange
                    ? $"[0x{conflictingRange.Start:X},0x{conflictingRange.End:X})"
                    : "unavailable";
                Console.Error.WriteLine($"[graphics] IRX-ATLAS CPU AUTHORITY REFUSED: index={index}; " +
                                        $"descriptor={source.Token}; generation={source.Generation}; " +
                                        $"address=0x{resource->Address:X}; bytes={extent.Size}; " +
                                        $"format={format}; layout=0x{resource->Description.Layout:X}; " +
                                        $"flags=0x{resource->Description.Flags:X}; firstMip={firstMip}; mips={count}; "
                                        +
                                        $"extent={resource->Description.Width}x{resource->Description.Height}; " +
                                        $"readiness={readiness}; historyIncomplete={historyIncomplete}; " +
                                        $"historyOverlap={historyOverlap}; conflictingRange={overlap}.");
                ReportTextureBackingFailure(queue, [binding]);

                throw new InvalidOperationException(historyIncomplete
                    ? "IRX-ATLAS CPU source authority refused: GPU-writable history incomplete."
                    : "IRX-ATLAS CPU source overlaps GPU-writable history.");
            }

            if (!UploadSampledTextureView(queue, binding))
            {
                Console.Error.WriteLine($"[graphics] IRX-ATLAS descriptor={index}; generation={source.Generation}; " +
                                        $"address=0x{resource->Address:X}; firstMip={firstMip}; mips={count}; format={format}; "
                                        +
                                        $"flags=0x{resource->Description.Flags:X}; layout=0x{resource->Description.Layout:X}.");
                ReportTextureBackingFailure(queue, [binding]);

                throw new InvalidOperationException($"IRX-ATLAS texture {index} CPU upload refused.");
            }
        }

        return new AtlasInput(source, host, firstMip, count, format, feedback, diagnostic);
    }

    private static bool AreDisjointAtlasAllocations(ResourceObject* first, ResourceObject* second)
    {
        return ResourceFootprint(first->Description, out var firstFootprint) &&
               ResourceFootprint(second->Description, out var secondFootprint) &&
               MaximumDepthDisjointVirtualRanges(first->Address, firstFootprint.Size, second->Address,
                   secondFootprint.Size);
    }

    private static void ExecuteDecorationMaterialDraw(nint queue, DecorationAtlasDraw draw)
    {
        ValidateDecorationTargets(queue, draw.Targets);
        Span<byte> constants = stackalloc byte[DecorationAtlasCompiler.ConstantBytes];

        if (!TryReadAtlasSnapshot(draw, constants, out var materials, out var materialBytes, out var reason))
        {
            throw new InvalidOperationException($"{GetDecorationPassName(draw.Pass)} snapshot refused: {reason}.");
        }

        try
        {
            var snapshot = materials.AsSpan(0, materialBytes);
            CaptureAtlasSnapshot(draw.Pass, constants, snapshot);
            Span<byte> upload = stackalloc byte[DecorationAtlasCompiler.UploadBytes];

            ExecuteAtlasSnapshot(queue, draw, constants, snapshot, upload);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(materials);
        }
    }

    private static void ValidateDecorationTargets(nint queue, ReadOnlySpan<ColorPassAttachment> targets)
    {
        if (queue == 0)
        {
            throw new InvalidOperationException("Decoration submission requires a host queue.");
        }

        // Pairwise backing checks are bounded by the five guest color slots.
        for (var slot = 0; slot < targets.Length; slot++)
        {
            var target = targets[slot];

            if (target.Resource == 0)
            {
                continue;
            }

            if (!IsAtlasTargetCurrent(target, queue))
            {
                throw new InvalidOperationException($"Decoration slot {slot} backing or writer queue changed.");
            }

            for (var earlierSlot = 0; earlierSlot < slot; earlierSlot++)
            {
                var earlier = targets[earlierSlot];

                if (earlier.Resource == 0)
                {
                    continue;
                }

                var first = (ResourceObject*)earlier.Resource;
                var second = (ResourceObject*)target.Resource;

                if (!AreDisjointAtlasAllocations(first, second))
                {
                    throw new InvalidOperationException(
                        $"Decoration slots {earlierSlot}/{slot} have overlapping virtual backing.");
                }

                if (!TryProveTextureTransferBacking(first, second, out _, out var reason))
                {
                    throw new InvalidOperationException(
                        $"Decoration slots {earlierSlot}/{slot} backing separation unproved: {reason}.");
                }
            }
        }
    }

    private static bool IsAtlasTargetCurrent(in ColorPassAttachment target, nint queue)
    {
        if (!IsResource(target.Resource))
        {
            return false;
        }

        var backing = (ResourceObject*)target.Resource;
        var writer = GetColorSubresourceWriter(target.Resource, target.Subresource);

        return backing->Generation == target.ResourceGeneration && backing->HostResource == target.Host &&
               (writer == 0 || writer == queue) &&
               !HasConflictingDiagnosticWriter(target.Resource, target.Subresource, queue);
    }

    private static void ExecuteAtlasSnapshot(nint queue, DecorationAtlasDraw draw, ReadOnlySpan<byte> constants,
        ReadOnlySpan<byte> materials, Span<byte> upload)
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
            packed = DecorationPackedChannelsCompiler.TryPack(constants, materials, upload, draw.WritableOutputs,
                out begin, out end, out readsBase, out reason);
            baseIndex = DecorationAtlasCompiler.Word(constants, MaterialBaseOffset);
        }
        else if (blend)
        {
            packed = DecorationBlendCompiler.TryPack(constants, materials, upload, out end, out baseIndex,
                out _, out reason);
        }
        else
        {
            packed = DecorationAtlasCompiler.TryPack(constants, materials, upload, out begin, out end, out baseIndex,
                out readsBase, out reason);
        }

        var passName = GetDecorationPassName(draw.Pass);

        if (!packed)
        {
            throw new InvalidOperationException($"{passName} material admission: {reason}.");
        }

        if (blend)
        {
            var extent = DecorationAtlasCompiler.Word(upload, sizeof(uint));

            if (extent != draw.Viewport.Width || extent != draw.Viewport.Height)
            {
                throw new InvalidOperationException(
                    "Decoration blend constant extent differs from the selected output mip.");
            }

            // Material zero replaces both bases in the admitted packed-secondary pass.
            readsBase = false;
        }

        var descriptorCount =
            family ? DecorationPackedChannelsCompiler.DescriptorCount : DecorationAtlasCompiler.DescriptorCount;
        var inputs = new AtlasInput?[descriptorCount];
        var samplers = new D3D12_SAMPLER_DESC[inputs.Length];
        Array.Fill(samplers, AtlasPointSampler());
        var samplerTokens = new List<(ulong Handle, DescriptorToken Token)>();
        var cache = new Dictionary<uint, AtlasInput>();

        AtlasInput GetInput(uint index)
        {
            if (!cache.TryGetValue(index, out var input))
            {
                input = ResolveAtlasInput(queue, draw, index);
                cache.Add(index, input);
            }

            return input;
        }

        void BindLayerTexture(uint texture, uint sampler, int slot)
        {
            inputs[slot] = GetInput(texture);

            if (!TryReadNativeSampler(draw.Heaps, sampler, out samplers[slot], out var handle, out var token))
            {
                throw new InvalidOperationException($"{passName} sampler index {sampler} refused.");
            }

            samplerTokens.Add((handle, token));
        }

        if (readsBase)
        {
            inputs[0] = GetInput(baseIndex);

            if (family)
            {
                for (var slot = 1; slot < GuestDecorationTargetCount; slot++)
                {
                    if ((draw.WritableOutputs & (1U << slot)) != 0)
                    {
                        var offset = MaterialBaseOffset + slot * MaterialBaseStride;
                        inputs[slot] = GetInput(DecorationAtlasCompiler.Word(constants, offset));
                    }
                }
            }
        }

        var firstLayerSlot = blend ? DecorationBlendCompiler.LayerDescriptorStart : 1;
        var compactBindings = family || blend ? new Dictionary<(uint Texture, uint Sampler), int>() : null;
        var compactStart = blend
            ? DecorationBlendCompiler.LayerDescriptorStart
            : DecorationPackedChannelsCompiler.LayerDescriptorStart;

        void RemapLayerTexture(Span<byte> layer, int textureOffset, int samplerOffset,
            Dictionary<(uint Texture, uint Sampler), int> bindings)
        {
            var key = (Texture: DecorationAtlasCompiler.Word(layer, textureOffset),
                Sampler: DecorationAtlasCompiler.Word(layer, samplerOffset));

            if (!bindings.TryGetValue(key, out var slot))
            {
                slot = compactStart + bindings.Count;

                if (slot >= inputs.Length)
                {
                    throw new InvalidOperationException(
                        $"Decoration material mask 0x{draw.WritableOutputs:X} exceeded its texture/sampler budget.");
                }

                BindLayerTexture(key.Texture, key.Sampler, slot);
                bindings.Add(key, slot);
            }

            BinaryPrimitives.WriteUInt32LittleEndian(layer[textureOffset..], (uint)slot);
        }

        var atlas = draw.Pass == DecorationMaterialPass.Atlas;
        var retainedLayerCount = atlas || family
            ? DecorationAtlasCompiler.GetRetainedLayerCount(upload)
            : checked((int)(end - begin));

        for (var layerIndex = 0; layerIndex < retainedLayerCount; layerIndex++)
        {
            var layer = upload.Slice(AtlasUploadHeaderBytes + layerIndex * DecorationAtlasCompiler.MaterialBytes,
                DecorationAtlasCompiler.MaterialBytes);

            if (blend && compactBindings is not null)
            {
                RemapLayerTexture(layer, DecorationBlendCompiler.PrimaryTextureOffset,
                    DecorationBlendCompiler.LayerSamplerOffset, compactBindings);

                if (DecorationBlendCompiler.NeedsSecondaryTexture(layer))
                {
                    RemapLayerTexture(layer, DecorationBlendCompiler.SecondaryTextureOffset,
                        DecorationBlendCompiler.LayerSamplerOffset, compactBindings);
                }

                continue;
            }

            if (compactBindings is not null)
            {
                if (DecorationAtlasCompiler.IsUploadedMask(upload, layerIndex))
                {
                    if (DecorationAtlasCompiler.NeedsUploadedTexture(upload, layerIndex, layer))
                    {
                        RemapLayerTexture(layer, DecorationPackedChannelsCompiler.GetLayerTextureOffset(0),
                            DecorationPackedChannelsCompiler.GetLayerSamplerOffset(0), compactBindings);
                    }

                    continue;
                }

                for (var logicalSlot = 0; logicalSlot < GuestDecorationTargetCount; logicalSlot++)
                {
                    if ((draw.WritableOutputs & (1U << logicalSlot)) != 0 &&
                        DecorationPackedChannelsCompiler.NeedsLayerTexture(layer, logicalSlot))
                    {
                        RemapLayerTexture(layer, DecorationPackedChannelsCompiler.GetLayerTextureOffset(logicalSlot),
                            DecorationPackedChannelsCompiler.GetLayerSamplerOffset(logicalSlot), compactBindings);
                    }
                }

                continue;
            }

            if (atlas
                    ? DecorationAtlasCompiler.NeedsUploadedTexture(upload, layerIndex, layer)
                    : DecorationAtlasCompiler.NeedsTexture(layer))
            {
                BindLayerTexture(DecorationAtlasCompiler.Word(layer, 0),
                    DecorationAtlasCompiler.Word(layer, AtlasLayerSamplerOffset), firstLayerSlot + layerIndex);
            }
        }

        foreach (var source in cache.Values)
        {
            if (!IsTextureSourceCurrent(source.Source)
                || ((ResourceObject*)source.Source.Resource)->HostResource != source.Host)
            {
                throw new InvalidOperationException("IRX-ATLAS input descriptor changed during preparation.");
            }
        }

        foreach (var (handle, token) in samplerTokens)
        {
            if (!TryReadMappingRecord(handle, out DescriptorToken after) || after.Tag != token.Tag
                                                                         || after.Kind != token.Kind
                                                                         || after.Id != token.Id)
            {
                throw new InvalidOperationException("IRX-ATLAS sampler descriptor changed during preparation.");
            }
        }

        // A utility context is submitted only after the preceding guest segment has
        // completed. Keep its descriptors and upload alive until the completion fence.
        using var utility = AcquireUtilityContext((ulong)upload.Length, (uint)descriptorCount);
        nint samplerHeap = 0;
        var feedbackCopies = new Dictionary<AtlasInput, nint>();
        ulong feedbackBytes = 0;

        try
        {
            if (!CreateIndexedUiHeap(1, (uint)descriptorCount, out samplerHeap))
            {
                throw new InvalidOperationException("IRX-ATLAS host sampler heap allocation failed.");
            }

            MapPlanarColorUpload(utility.Upload, upload);
            var views = (ID3D12DescriptorHeap*)utility.Heap;
            var filters = (ID3D12DescriptorHeap*)samplerHeap;
            var cpu = views->GetCPUDescriptorHandleForHeapStart();
            var filter = filters->GetCPUDescriptorHandleForHeapStart();
            var transitions = new HashSet<(nint Host, uint Mip)>();

            // Make feedback snapshots before transitioning any original SRV mips.
            foreach (var source in cache.Values)
            {
                if (!source.Feedback || feedbackCopies.ContainsKey(source))
                {
                    continue;
                }

                var description = ((ResourceObject*)source.Source.Resource)->Description;
                var scratch = RecordAtlasFeedbackSnapshot(utility.List, source.Host, source.FirstMip,
                    source.MipCount, description.Width, description.Height, ref feedbackBytes);
                feedbackCopies.Add(source, scratch);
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
                                ? ReadDescriptorUInt32(raw, 8)
                                : 5768U
                        };
                        view.Anonymous.Texture2D.MipLevels = input.MipCount;
                        _host->CreateShaderResourceView((ID3D12Resource*)feedbackCopies[input], &view, cpu);
                    }
                    else
                    {
                        WriteHostTextureShaderView(input.Source, input.Host, cpu);
                    }

                    for (var mip = input.FirstMip; !input.Feedback && mip < input.FirstMip + input.MipCount; mip++)
                    {
                        if (transitions.Add((input.Host, mip)))
                        {
                            TransitionHostResource(utility.List, input.Host, 0, AtlasShaderRead, mip);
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
                    _host->CreateShaderResourceView(null, &empty, cpu);
                }

                var sampler = samplers[i];
                _host->CreateSampler(&sampler, filter);
                cpu.ptr += _host->GetDescriptorHandleIncrementSize(0);
                filter.ptr += _host->GetDescriptorHandleIncrementSize((D3D12_DESCRIPTOR_HEAP_TYPE)1);
            }

            RecordDecorationMaterialDraw(utility, filters, draw.Targets, draw.Viewport, draw.Scissor, draw.Pass,
                draw.WritableOutputs);

            foreach (var (host, mip) in transitions)
            {
                TransitionHostResource(utility.List, host, AtlasShaderRead, 0, mip);
            }

            utility.SubmitAndWait(queue);
            CheckHostResult(_host->GetDeviceRemovedReason(), "decoration atlas device status");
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
                        MarkDecorationDiagnosticWrite(queue, target.Resource, target.Subresource);
                    }
                    else
                    {
                        PublishCompleteColorMip(queue, target.Resource, target.Subresource);
                    }
                }
            }

            Interlocked.Increment(ref _draws);
            var completed = draw.Pass switch
            {
                DecorationMaterialPass.Atlas => Interlocked.Increment(ref _atlasCompleted),
                DecorationMaterialPass.SparseBlend => Interlocked.Increment(ref _decorationBlendCompleted),
                DecorationMaterialPass.ColorAndNormal => Interlocked.Increment(ref _decorationNormalCompleted),
                DecorationMaterialPass.MaterialFamily => Interlocked.Increment(ref _decorationFamilyCompleted),
                _ => throw new ArgumentOutOfRangeException(nameof(draw))
            };

            if (completed <= 8 || (completed & (completed - 1)) == 0)
            {
                Console.Error.WriteLine($"[graphics] {passName} GPU COMPLETED: " +
                                        $"count={completed}; writeMask=0x{draw.WritableOutputs:X}; " +
                                        $"mip={draw.Targets[0].Subresource}; layers={begin}..{end}; "
                                        +
                                        $"baseRead={readsBase}; uniqueTextures={cache.Count}; diagnostic={diagnostic}.");
            }
        }
        finally
        {
            foreach (var scratch in feedbackCopies.Values)
            {
                ReleaseHostObject(scratch);
            }

            ReleaseHostObject(samplerHeap);
        }
    }

    // Snapshot only already initialized, same-queue mips. RGBA8 family copies
    // are byte preserving; no simultaneous read/write of the target mip.
    private static nint RecordAtlasFeedbackSnapshot(nint list, nint source, uint first, uint count,
        ulong width, uint height, ref ulong bytes)
    {
        const ulong budget = 64UL * 1024 * 1024;

        if (count is 0 or > 16 || first >= 16 || count > 16 - first || width is 0 or > 16384 || height is 0 or > 16384)
        {
            throw new InvalidOperationException("IRX-ATLAS feedback snapshot extent refused.");
        }

        var w = Math.Max(1U, (uint)(width >> (int)first));
        var h = Math.Max(1U, height >> (int)first);
        ulong charge = 0;

        for (var mip = 0U; mip < count; mip++)
        {
            charge += (ulong)Math.Max(1U, w >> (int)mip) * Math.Max(1U, h >> (int)mip) * 4;
        }

        if (charge > budget || bytes > budget - charge)
        {
            throw new InvalidOperationException("IRX-ATLAS feedback snapshot budget exceeded.");
        }

        var description = RasterTexture((int)w, (int)h, 0);
        description.Format = 27; // RGBA8 typeless: preserve linear/sRGB SRV interpretation.
        description.MipLevels = (ushort)count;
        nint scratch = 0;

        try
        {
            CheckHostResult(CreateHostResource(description, 1, 0, &scratch), "atlas feedback snapshot");
            RequireHostObject(scratch, "atlas feedback snapshot");
            TransitionHostResource(list, scratch, 0, CopyDestination);

            for (var mip = 0U; mip < count; mip++)
            {
                TransitionHostResource(list, source, 0, CopySource, first + mip);
                RecordGpuTextureSubresourceCopy((ID3D12GraphicsCommandList*)list, scratch, source,
                    new GpuTextureSubresourceCopy(first + mip, mip));
                TransitionHostResource(list, source, CopySource, 0, first + mip);
            }

            TransitionHostResource(list, scratch, CopyDestination, AtlasShaderRead);
            bytes += charge;
            var result = scratch;
            scratch = 0;

            return result;
        }
        finally
        {
            ReleaseHostObject(scratch);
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

    private static void RecordAtlasDraw(UtilityContext utility, ID3D12DescriptorHeap* filters, nint target,
        nuint descriptor, uint mip, D3D12_VIEWPORT viewport, RECT scissor)
    {
        ReadOnlySpan<ColorPassAttachment> attachments = [new(0, target, descriptor, mip, false)];

        RecordDecorationMaterialDraw(utility, filters, attachments, viewport, scissor, DecorationMaterialPass.Atlas);
    }

    private static void RecordDecorationMaterialDraw(UtilityContext utility, ID3D12DescriptorHeap* filters,
        ReadOnlySpan<ColorPassAttachment> attachments, D3D12_VIEWPORT viewport, RECT scissor,
        DecorationMaterialPass pass, byte familyMask = 0)
    {
        var pipeline = GetDecorationMaterialPipeline(pass, familyMask);
        var views = (ID3D12DescriptorHeap*)utility.Heap;
        var commands = (ID3D12GraphicsCommandList*)utility.List;
        var heaps = stackalloc nint[2] { (nint)views, (nint)filters };
        commands->SetDescriptorHeaps(2, (ID3D12DescriptorHeap**)heaps);
        commands->SetGraphicsRootSignature((ID3D12RootSignature*)pipeline.Root);
        commands->SetPipelineState((ID3D12PipelineState*)pipeline.Pipeline);
        commands->SetGraphicsRootDescriptorTable(0, views->GetGPUDescriptorHandleForHeapStart());
        commands->SetGraphicsRootDescriptorTable(1, filters->GetGPUDescriptorHandleForHeapStart());
        var materialAddress = ((ID3D12Resource*)utility.Upload)->GetGPUVirtualAddress();

        if (pass is DecorationMaterialPass.ColorAndNormal or DecorationMaterialPass.MaterialFamily)
        {
            // The packer bounds all material byte offsets before the raw SRV is bound.
            commands->SetGraphicsRootShaderResourceView(2, materialAddress);
        }
        else
        {
            commands->SetGraphicsRootConstantBufferView(2, materialAddress);
        }

        commands->IASetPrimitiveTopology((D3D_PRIMITIVE_TOPOLOGY)4);
        commands->RSSetViewports(1, &viewport);
        commands->RSSetScissorRects(1, &scissor);
        BindColorPassAttachments(utility.List, attachments, null);
        commands->DrawInstanced(3, 1, 0, 0);
        commands->OMSetRenderTargets(0, null, false, null);

        foreach (var attachment in attachments)
        {
            if (attachment.Host != 0)
            {
                TransitionHostResource(utility.List, attachment.Host, ColorPassTargetState, 0, attachment.Subresource);
            }
        }
    }

    private static (nint Root, nint Pipeline) CreateAtlasPipeline()
    {
        return CreateDecorationMaterialPipeline(DecorationAtlasCompiler.PixelSource, DecorationMaterialPass.Atlas);
    }

    private static (nint Root, nint Pipeline) CreateDecorationMaterialPipeline(string pixelSource,
        DecorationMaterialPass pass, byte familyMask = 0)
    {
        var writableSlots = GetDecorationWritableSlots(pass, familyMask);
        var family = pass == DecorationMaterialPass.MaterialFamily;
        var descriptorCount = family
            ? DecorationPackedChannelsCompiler.DescriptorCount
            : DecorationAtlasCompiler.DescriptorCount;

        if (_host == null)
        {
            return default;
        }

        if (family)
        {
            var features = default(D3D12_FEATURE_DATA_D3D12_OPTIONS);

            if (_host->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_D3D12_OPTIONS, &features,
                    (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS)) < 0 ||
                features.ResourceBindingTier < D3D12_RESOURCE_BINDING_TIER.D3D12_RESOURCE_BINDING_TIER_2)
            {
                Console.Error.WriteLine(
                    "[graphics] Decoration material family requires resource binding tier 2 or higher.");

                return default;
            }
        }

        var vertex = CompileHostShader(DecorationAtlasCompiler.VertexSource, "vs_5_1", Console.Error);
        var pixel = CompileHostShader(pixelSource, "ps_5_1", Console.Error);

        if (vertex == null || pixel == null)
        {
            return default;
        }

        var ranges = stackalloc D3D12_DESCRIPTOR_RANGE1[2];
        var parameters = stackalloc D3D12_ROOT_PARAMETER1[3];

        for (var i = 0; i < 2; i++)
        {
            ranges[i] = new D3D12_DESCRIPTOR_RANGE1
            {
                RangeType = (D3D12_DESCRIPTOR_RANGE_TYPE)(i == 0 ? 0 : 3),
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
            ShaderRegister = recordsAsBuffer ? (uint)descriptorCount : 0U
        };
        var signature = new D3D12_VERSIONED_ROOT_SIGNATURE_DESC { Version = (D3D_ROOT_SIGNATURE_VERSION)2 };
        signature.Anonymous.Desc_1_1 = new D3D12_ROOT_SIGNATURE_DESC1 { NumParameters = 3, pParameters = parameters };
        nint blob = 0, errors = 0;
        void* root = null;
        void* pipeline = null;

        try
        {
            CheckHostResult(SerializeWorkbenchRoot(&signature, &blob, &errors), "IRX-ATLAS root serialization");
            RequireHostObject(blob, "IRX-ATLAS root blob");
            var rootBytes = ReadShaderBlob(blob, MaximumRootSignatureBytes);
            var rootId = RootSignatureId;

            fixed (byte* bytes = rootBytes)
            {
                CheckHostResult(CreateWorkbenchRootSignature(0, bytes, (nuint)rootBytes.Length, &rootId, &root),
                    "IRX-ATLAS native root");
            }

            RequireHostObject((nint)root, "IRX-ATLAS native root");

            fixed (byte* v = vertex)
            fixed (byte* p = pixel)
            {
                var state = CreateEntityMaskHostState((ID3D12RootSignature*)root);
                state.VS = new D3D12_SHADER_BYTECODE { pShaderBytecode = v, BytecodeLength = (nuint)vertex.Length };
                state.PS = new D3D12_SHADER_BYTECODE { pShaderBytecode = p, BytecodeLength = (nuint)pixel.Length };
                state.DSVFormat = 0;
                state.DepthStencilState.DepthEnable = false;
                state.DepthStencilState.DepthWriteMask = 0;
                state.DepthStencilState.StencilEnable = false;
                state.NumRenderTargets = (uint)BitOperations.Log2(writableSlots) + 1;
                var active = state.BlendState.RenderTarget[0];
                var hole = active;
                hole.RenderTargetWriteMask = 0;

                for (var slot = 0; slot < D3D12.D3D12_SIMULTANEOUS_RENDER_TARGET_COUNT; slot++)
                {
                    state.RTVFormats[slot] = slot == 0 ? (DXGI_FORMAT)AtlasFormat :
                        slot < state.NumRenderTargets ? DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM :
                        DXGI_FORMAT.DXGI_FORMAT_UNKNOWN;
                    state.BlendState.RenderTarget[slot] = (writableSlots & (1U << slot)) != 0
                        ? active
                        : hole;
                }

                state.BlendState.IndependentBlendEnable = state.NumRenderTargets > 1;
                var id = PipelineId;
                CheckHostResult(CreateWorkbenchGraphicsPipeline(&state, &id, &pipeline), "IRX-ATLAS host PSO");
            }

            RequireHostObject((nint)pipeline, "IRX-ATLAS host PSO");
            var result = ((nint)root, (nint)pipeline);
            root = pipeline = null;
            Console.Error.WriteLine($"[graphics] Decoration material host PSO created: writeMask=0x{writableSlots:X}.");

            return result;
        }
        finally
        {
            ReleaseHostObject((nint)root);
            ReleaseHostObject((nint)pipeline);
            ReleaseHostObject(blob);
            ReleaseHostObject(errors);
        }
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
