// SPDX-License-Identifier: GPL-3.0-or-later
using System.Buffers;
using System.Security.Cryptography;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources;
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
    private const int BlendHostTargetCount = 3;
    private const int BlendSecondaryTarget = 2;
    private const uint BlendWritableSlots = 0b101;
    private const uint AtlasShaderRead = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
    private const string AtlasRootHash = "8C104ACA2E456DAAA1BEA0E98364F76F9D22D1FEBCDDB5AAE66A92CE965168C2";
    private static readonly Lazy<(nint Root, nint Pipeline)> AtlasPipeline = new(CreateAtlasPipeline);
    private static readonly Lazy<(nint Root, nint Pipeline)> DecorationBlendPipeline =
        new(() => CreateDecorationMaterialPipeline(DecorationBlendCompiler.PixelSource, blend: true));
    private static long _atlasCompleted;
    private static long _decorationBlendCompleted;
    private static int _atlasSnapshots;
    private static readonly Lock AtlasBindingGate = new();
    private static AtlasBindingPlan? _atlasBindingPlan;
    private static AtlasBindingPlan? _blendBindingPlan;
    private sealed record AtlasBindingPlan(uint Slot, ulong MaterialOffset, ulong ConstantOffset);

    private static bool HasAtlasState(GraphicsPipelineMetadata metadata, bool blend)
    {
        if (!metadata.IsStream || !metadata.CompleteStream || metadata.State.Count != 8 ||
            metadata.State.Select(static s => s.Kind).Distinct().Count() != 8 || metadata.InputLayout is { Length: > 0 })
        {
            return false;
        }
        foreach (var record in metadata.State)
        {
            var expected = record.Kind switch
            {
                8 => blend ? "FD498AD1EB01A6F37A15238F976D0DD92770661A3685E511C033245F19DB5CDE"
                    : "B16CD535827E38638648A7E9E800758FB23B7C226FF56FDA68D5EEE4EBDF2FEE",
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
        var pixel = metadata.Shaders.SingleOrDefault(static s => s.Stage == 2 &&
            s.Hash is DecorationAtlasCompiler.PixelHash or DecorationBlendCompiler.PixelHash);
        if (pixel == null)
        {
            return false;
        }
        var blend = pixel.Hash == DecorationBlendCompiler.PixelHash;

        if (_host == null || Host(self) == 0 || *(uint*)(self + 0x10) != 0 || !HasAtlasState(metadata, blend) ||
            metadata.Root == 0 || metadata.Root != state.Graphics.Signature || !IsRootSignature(metadata.Root) ||
            Convert.ToHexString(SHA256.HashData(RootSignatureBlob(metadata.Root))) != AtlasRootHash ||
            state.Topology != 4 || vertices != 3 || instances != 1 || first != 0 || firstInstance != 0 ||
            state.Targets.Length != 5 || state.Depth.HasValue || state.Vertices.Count != 0 ||
            state.Viewports is not [var viewport] || state.Scissors is not [var scissor] ||
            viewport.TopLeftX != 0 || viewport.TopLeftY != 0 || viewport.MinDepth != 0 || viewport.MaxDepth != 1 ||
            !float.IsFinite(viewport.Width) || !float.IsFinite(viewport.Height) ||
            viewport.Width is < 1 or > 16384 || viewport.Height is < 1 or > 16384 ||
            viewport.Width != MathF.Truncate(viewport.Width) || viewport.Height != MathF.Truncate(viewport.Height) ||
            scissor.left != 0 || scissor.top != 0 || scissor.right != (int)viewport.Width || scissor.bottom != (int)viewport.Height ||
            state.MemoryBoundaries.Count >= MaximumMemoryOperations || state.HostViews.Count >= MaximumCommandHostViews)
        {
            return RejectAtlas("fixed pipeline, root, full mip coverage or draw arguments differ");
        }
        if (!TryGetAtlasBindingPlan(pixel, blend, out var bindingPlan) || bindingPlan == null ||
            !state.Graphics.Tables.TryGetValue(bindingPlan.Slot,out var table) ||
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
            [DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM_SRGB, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
                DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM];
        var targetCount = blend ? BlendHostTargetCount : 1;
        var writableSlots = blend ? BlendWritableSlots : 1U;
        var targets = new ColorPassAttachment[targetCount];

        if (!TryResolveColorPassAttachments(self, state.Targets.AsSpan(0, targetCount), formats[..targetCount],
                (ulong)viewport.Width, (uint)viewport.Height, 0, 0, targets, allowMipViews: true,
                writableSlots: writableSlots))
        {
            return RejectAtlas("RTV0 mip view or extent");
        }
        foreach (var target in targets)
        {
            if (target.Resource != 0 && (!SupportsColorSubresourceTracking(((ResourceObject*)target.Resource)->Description) ||
                ((ResourceObject*)target.Resource)->Description.DepthOrArraySize != 1))
            {
                return RejectAtlas("decoration output requires a single-slice tracked mip texture");
            }
        }

        if ((blend ? DecorationBlendPipeline.Value : AtlasPipeline.Value).Pipeline == 0)
        {
            return RejectAtlas("host shader compilation or PSO creation");
        }
        foreach (var heap in heaps)
        {
            state.RetainObject(heap);
        }
        var draw = new DecorationAtlasDraw(state, heaps, materialHandle, constantHandle, targets,
            ((ResourceObject*)targets[0].Resource)->Generation,
            blend ? ((ResourceObject*)targets[BlendSecondaryTarget].Resource)->Generation : 0, viewport, scissor);
        SealMemoryBoundary(self,state,null,null,copy:new DeferredCopy(0,0,0,DecorationAtlas:draw));
        var passName = blend ? "Decoration blend" : "IRX-ATLAS";

        TraceGraphicsSuccess($"[graphics] {passName}: RECORDED mip={targets[0].Subresource}; " +
                             $"writeMask=0x{writableSlots:X}; generation={draw.TargetGeneration}.");
        return true;
    }

    private static bool TryGetAtlasBindingPlan(PipelineShader pixel, bool blend, out AtlasBindingPlan? plan)
    {
        lock (AtlasBindingGate)
        {
            plan = blend ? _blendBindingPlan : _atlasBindingPlan;
            if (plan != null)
            {
                return true;
            }
            try
            {
                var native = NativeProgramReader.Read(ShaderContainer.Parse(pixel.Container.Bytes));
                if (native.Count != 1)
                {
                    return false;
                }
                var bindings = NativeBindingMetadata.ReadArchiveResources(native[0].UsedResources);
                if (!NativeBindingMetadata.TryFindUnique(bindings,0,19,3,out var material) ||
                    !NativeBindingMetadata.TryFindUnique(bindings,2,4,3,out var constant) ||
                    !NativeBindingMetadata.TryFindUnique(bindings,1,15,4,out _) ||
                    material.ShapeOrStride != DecorationAtlasCompiler.MaterialBytes || material.DescriptorDwords != 4 ||
                    constant.DescriptorDwords != 4 || material.Slot != constant.Slot || material.UserData != constant.UserData ||
                    !material.TryGetTableByteOffset(out var materialOffset) || !constant.TryGetTableByteOffset(out var constantOffset))
                {
                    return false;
                }
                plan = new AtlasBindingPlan(material.Slot,materialOffset,constantOffset);
                if (blend)
                {
                    _blendBindingPlan = plan;
                }
                else
                {
                    _atlasBindingPlan = plan;
                }
                return true;
            }
            catch (InvalidDataException exception)
            {
                return RejectAtlas(exception.Message);
            }
        }
    }

    private static bool RejectAtlas(string reason)
    {
        Console.Error.WriteLine($"[graphics] IRX-ATLAS refused: {reason}.");
        return false;
    }

    private static bool TryReadAtlasSnapshot(DecorationAtlasDraw draw, Span<byte> constants, out byte[] materials,
        out int materialBytes)
    {
        materials = [];
        materialBytes = 0;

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
                    HasGpuWritableBackingOverlap(cbv.Address, (ulong)constants.Length) ||
                    !TryReadGuestMemory(buffer.Address, rented.AsSpan(0, buffer.Length)) ||
                    !TryReadGuestMemory(cbv.Address, constants))
                {
                    return false;
                }
            }

            if (!TryReadMappingRecord(draw.MaterialHandle, out DescriptorToken after) || after.Tag != token.Tag ||
                after.Kind != token.Kind || after.Id != token.Id ||
                !TryReadConstantDescriptor(draw.ConstantsHandle, constants.Length, out var next) ||
                !MatchesConstantDescriptor(cbv, next))
            {
                return false;
            }

            materials = rented;
            materialBytes = buffer.Length;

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

    private static void CaptureAtlasSnapshot(ReadOnlySpan<byte> constants, ReadOnlySpan<byte> materials)
    {
        var directory = Environment.GetEnvironmentVariable("IRX_DRAW_CAPTURE_DIR");
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }
        var count = Interlocked.Increment(ref _atlasSnapshots);
        if (count > 8)
        {
            return;
        }
        try
        {
            var path = Path.Combine(directory, $"atlas-{count:D2}-{Guid.NewGuid():N}");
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

    private sealed record AtlasInput(TextureSource Source, nint Host, uint FirstMip, uint MipCount, uint Format,
        bool Feedback, bool Diagnostic);

    private static AtlasInput ResolveAtlasInput(nint queue, DecorationAtlasDraw draw, uint index)
    {
        if (!TryNativeHeapAddress(draw.Heaps,0,index,out var handle) ||
            !TryGetTextureSource(draw.State,handle,out var source) || source == null ||
            !TryGetTextureView(source,out var format) || !SupportsHostTextureAccess(format,D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_SAMPLE))
        {
            throw new InvalidOperationException($"IRX-ATLAS texture index {index} is not a supported live Texture2D SRV.");
        }
        draw.State.RetainObject(source.Resource);
        if (MaterializeHostResource(source.Resource,out var host) < 0 || host == 0 || !IsTextureSourceCurrent(source))
        {
            throw new InvalidOperationException($"IRX-ATLAS texture {index} materialization or generation changed.");
        }
        var resource = (ResourceObject*)source.Resource;
        var firstMip = source.Description is { } view ? ReadDescriptorUInt32(view,16) : 0U;
        var count = source.Description is { } viewBytes ? ReadDescriptorUInt32(viewBytes,20) : uint.MaxValue;
        count = count == uint.MaxValue ? resource->Description.MipLevels - firstMip : count;
        if (count == 0 || firstMip >= resource->Description.MipLevels || count > resource->Description.MipLevels - firstMip)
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
                ReadDescriptorUInt32(feedbackView,28) != 0)))
        {
            throw new InvalidOperationException("IRX-ATLAS feedback view requires RGBA8 and zero resource LOD clamp.");
        }
        var readiness = GetSampledTextureReadiness(new PlanarColorTextureBinding(source,host),queue);
        var diagnostic = false;
        if (readiness == SampledTextureReadiness.Diagnostic && AllowDecorationDiagnostics)
        {
            for (var mip = firstMip; mip < firstMip + count; mip++)
            {
                if (!TryReadDecorationProducer(source.Resource, mip, queue, out var diagnosticMip))
                {
                    throw new InvalidOperationException($"IRX-ATLAS diagnostic input mip {mip} has no ordered producer.");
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
                throw new InvalidOperationException("Decoration source/output backing overlaps or has an unknown extent.");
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
            if (!ResourceFootprint(resource->Description,out var extent))
            {
                throw new InvalidOperationException("IRX-ATLAS CPU source footprint unavailable.");
            }
            lock (GpuWritableBackingGate)
            {
                if (_gpuWritableBackingHistoryIncomplete || HasGpuWritableBackingOverlap(resource->Address,extent.Size))
                {
                    throw new InvalidOperationException("IRX-ATLAS CPU source overlaps GPU-writable history.");
                }
            }
            if (!UploadTextureTexture(queue,source.Resource,host))
            {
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
        if (queue == 0 || !IsAtlasTargetCurrent(draw.Targets[0], draw.TargetGeneration, queue) ||
            (draw.IsBlend && !IsAtlasTargetCurrent(draw.Targets[BlendSecondaryTarget], draw.SecondaryGeneration, queue)))
        {
            throw new InvalidOperationException("Decoration target backing or writer queue changed.");
        }

        if (draw.IsBlend)
        {
            var first = (ResourceObject*)draw.Targets[0].Resource;
            var second = (ResourceObject*)draw.Targets[BlendSecondaryTarget].Resource;

            if (!AreDisjointAtlasAllocations(first, second))
            {
                throw new InvalidOperationException("Decoration blend outputs have overlapping virtual backing.");
            }

            if (!TryProveTextureTransferBacking(first, second, out _, out var reason))
            {
                throw new InvalidOperationException($"Decoration blend output backing separation unproved: {reason}.");
            }
        }
        Span<byte> constants = stackalloc byte[DecorationAtlasCompiler.ConstantBytes];
        if (!TryReadAtlasSnapshot(draw, constants, out var materials, out var materialBytes))
        {
            throw new InvalidOperationException("IRX-ATLAS material/constant snapshot not readable or coherent.");
        }

        try
        {
            var snapshot = materials.AsSpan(0, materialBytes);
            CaptureAtlasSnapshot(constants, snapshot);
            Span<byte> upload = stackalloc byte[DecorationAtlasCompiler.UploadBytes];

            ExecuteAtlasSnapshot(queue, draw, constants, snapshot, upload);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(materials);
        }
    }

    private static bool IsAtlasTargetCurrent(in ColorPassAttachment target, long generation, nint queue)
    {
        if (!IsResource(target.Resource))
        {
            return false;
        }

        var backing = (ResourceObject*)target.Resource;
        var writer = GetColorSubresourceWriter(target.Resource, target.Subresource);

        return backing->Generation == generation && backing->HostResource == target.Host &&
               (writer == 0 || writer == queue) &&
               !HasConflictingDiagnosticWriter(target.Resource, target.Subresource, queue);
    }

    private static void ExecuteAtlasSnapshot(nint queue, DecorationAtlasDraw draw, ReadOnlySpan<byte> constants,
        ReadOnlySpan<byte> materials, Span<byte> upload)
    {
        var readsBase = true;
        uint begin = 0;
        uint secondaryBase = 0;
        uint end;
        uint baseIndex;
        string reason;

        var packed = draw.IsBlend
            ? DecorationBlendCompiler.TryPack(constants, materials, upload, out end, out baseIndex,
                out secondaryBase, out reason)
            : DecorationAtlasCompiler.TryPack(constants, materials, upload, out begin, out end, out baseIndex,
                out readsBase, out reason);

        if (!packed)
        {
            throw new InvalidOperationException($"IRX-ATLAS material admission: {reason}.");
        }

        if (draw.IsBlend)
        {
            var extent = DecorationAtlasCompiler.Word(upload, sizeof(uint));

            if (extent != draw.Viewport.Width || extent != draw.Viewport.Height)
            {
                throw new InvalidOperationException("Decoration blend constant extent differs from the selected output mip.");
            }

            // The admitted material range starts at zero. Its first layer overwrites the primary base.
            readsBase = false;
        }

        var inputs = new AtlasInput?[DecorationAtlasCompiler.DescriptorCount];
        var samplers = new D3D12_SAMPLER_DESC[inputs.Length];
        Array.Fill(samplers,AtlasPointSampler());
        var samplerTokens = new List<(ulong Handle, DescriptorToken Token)>();
        var cache = new Dictionary<uint,AtlasInput>();
        AtlasInput GetInput(uint index)
        {
            if (!cache.TryGetValue(index,out var input))
            {
                input = ResolveAtlasInput(queue,draw,index);
                cache.Add(index,input);
            }
            return input;
        }
        if (readsBase)
        {
            inputs[0] = GetInput(baseIndex);
        }

        if (draw.IsBlend)
        {
            var secondary = GetInput(secondaryBase);
            var description = ((ResourceObject*)secondary.Source.Resource)->Description;

            if (secondary.FirstMip != 0 || secondary.MipCount != 1 || secondary.Format != 28 ||
                description.Width != 1 || description.Height != 1)
            {
                throw new InvalidOperationException("Decoration blend secondary base requires a single linear RGBA8 texel.");
            }

            inputs[DecorationBlendCompiler.SecondaryBaseDescriptor] = secondary;
        }

        var firstLayerSlot = draw.IsBlend ? DecorationBlendCompiler.LayerDescriptorStart : 1;

        for (var i = 0; i < end - begin; i++)
        {
            var layer = upload.Slice(16 + i * DecorationAtlasCompiler.MaterialBytes, DecorationAtlasCompiler.MaterialBytes);
            if (!DecorationAtlasCompiler.NeedsTexture(layer))
            {
                continue;
            }
            var slot = i + firstLayerSlot;
            inputs[slot] = GetInput(DecorationAtlasCompiler.Word(layer,0));
            var index = DecorationAtlasCompiler.Word(layer,0x58);
            if (!TryReadNativeSampler(draw.Heaps,index,out samplers[slot],out var handle,out var token))
            {
                throw new InvalidOperationException($"IRX-ATLAS sampler index {index} refused.");
            }
            samplerTokens.Add((handle,token));
        }
        foreach (var source in cache.Values)
        {
            if (!IsTextureSourceCurrent(source.Source) || ((ResourceObject*)source.Source.Resource)->HostResource != source.Host)
            {
                throw new InvalidOperationException("IRX-ATLAS input descriptor changed during preparation.");
            }
        }
        foreach (var (handle,token) in samplerTokens)
        {
            if (!TryReadMappingRecord(handle,out DescriptorToken after) || after.Tag != token.Tag || after.Kind != token.Kind || after.Id != token.Id)
            {
                throw new InvalidOperationException("IRX-ATLAS sampler descriptor changed during preparation.");
            }
        }
        // A utility context is submitted only after the preceding guest segment has
        // completed. Keep its descriptors and upload alive until the completion fence.
        using var utility = AcquireUtilityContext((ulong)upload.Length,DecorationAtlasCompiler.DescriptorCount);
        nint samplerHeap = 0;
        var feedbackCopies = new Dictionary<AtlasInput,nint>();
        ulong feedbackBytes = 0;
        try
        {
            if (!CreateIndexedUiHeap(1,DecorationAtlasCompiler.DescriptorCount,out samplerHeap))
            {
                throw new InvalidOperationException("IRX-ATLAS host sampler heap allocation failed.");
            }
            MapPlanarColorUpload(utility.Upload,upload);
            var views = (ID3D12DescriptorHeap*)utility.Heap;
            var filters = (ID3D12DescriptorHeap*)samplerHeap;
            var cpu = views->GetCPUDescriptorHandleForHeapStart();
            var filter = filters->GetCPUDescriptorHandleForHeapStart();
            var transitions = new HashSet<(nint Host,uint Mip)>();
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
                feedbackCopies.Add(source,scratch);
            }
            for (var i = 0; i < inputs.Length; i++)
            {
                if (inputs[i] is { } input)
                {
                    if (input.Feedback)
                    {
                        var view = new D3D12_SHADER_RESOURCE_VIEW_DESC { Format=(DXGI_FORMAT)input.Format,
                            ViewDimension=(D3D12_SRV_DIMENSION)4, Shader4ComponentMapping=input.Source.Description is { } raw ? ReadDescriptorUInt32(raw,8) : 5768U };
                        view.Anonymous.Texture2D.MipLevels=input.MipCount;
                        _host->CreateShaderResourceView((ID3D12Resource*)feedbackCopies[input],&view,cpu);
                    }
                    else
                    {
                        WriteHostTextureShaderView(input.Source,input.Host,cpu);
                    }
                    for (var mip=input.FirstMip; !input.Feedback && mip<input.FirstMip+input.MipCount; mip++)
                    {
                        if (transitions.Add((input.Host,mip)))
                        {
                            TransitionHostResource(utility.List,input.Host,0,AtlasShaderRead,mip);
                        }
                    }
                }
                else
                {
                    var empty = new D3D12_SHADER_RESOURCE_VIEW_DESC { Format=(DXGI_FORMAT)28, ViewDimension=(D3D12_SRV_DIMENSION)4, Shader4ComponentMapping=5768 };
                    empty.Anonymous.Texture2D.MipLevels=1;
                    _host->CreateShaderResourceView(null,&empty,cpu);
                }
                var sampler = samplers[i];
                _host->CreateSampler(&sampler,filter);
                cpu.ptr += _host->GetDescriptorHandleIncrementSize(0);
                filter.ptr += _host->GetDescriptorHandleIncrementSize((D3D12_DESCRIPTOR_HEAP_TYPE)1);
            }
            RecordDecorationMaterialDraw(utility, filters, draw.Targets, draw.Viewport, draw.Scissor, draw.IsBlend);
            foreach (var (host,mip) in transitions)
            {
                TransitionHostResource(utility.List,host,AtlasShaderRead,0,mip);
            }
            utility.SubmitAndWait(queue);
            CheckHostResult((int)_host->GetDeviceRemovedReason(), "decoration atlas device status");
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
                        PublishAtlasMip(queue, target.Resource, target.Subresource);
                    }
                }
            }
            Interlocked.Increment(ref _draws);
            var completed = draw.IsBlend
                ? Interlocked.Increment(ref _decorationBlendCompleted)
                : Interlocked.Increment(ref _atlasCompleted);

            if (completed<=8 || (completed & (completed-1))==0)
            {
                var passName = draw.IsBlend ? "Decoration blend" : "IRX-ATLAS";

                Console.Error.WriteLine($"[graphics] {passName} GPU COMPLETED: " +
                                        $"count={completed}; mip={draw.Targets[0].Subresource}; layers={begin}..{end}; " +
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
    private static nint RecordAtlasFeedbackSnapshot(nint list,nint source,uint first,uint count,
        ulong width,uint height,ref ulong bytes)
    {
        const ulong budget = 64UL * 1024 * 1024;
        if (count is 0 or > 16 || first >= 16 || count > 16 - first || width is 0 or > 16384 || height is 0 or > 16384)
        {
            throw new InvalidOperationException("IRX-ATLAS feedback snapshot extent refused.");
        }
        var w = Math.Max(1U,(uint)(width >> (int)first));
        var h = Math.Max(1U,height >> (int)first);
        ulong charge = 0;
        for (var mip=0U; mip<count; mip++)
        {
            charge += (ulong)Math.Max(1U,w >> (int)mip) * Math.Max(1U,h >> (int)mip) * 4;
        }
        if (charge > budget || bytes > budget-charge)
        {
            throw new InvalidOperationException("IRX-ATLAS feedback snapshot budget exceeded.");
        }
        var description=RasterTexture((int)w,(int)h,0);
        description.Format=27; // RGBA8 typeless: preserve linear/sRGB SRV interpretation.
        description.MipLevels=(ushort)count;
        nint scratch=0;
        try
        {
            CheckHostResult(CreateHostResource(description,1,0,&scratch),"atlas feedback snapshot");
            RequireHostObject(scratch,"atlas feedback snapshot");
            TransitionHostResource(list,scratch,0,CopyDestination);
            for (var mip=0U;mip<count;mip++)
            {
                TransitionHostResource(list,source,0,CopySource,first+mip);
                RecordGpuTextureSubresourceCopy((ID3D12GraphicsCommandList*)list,scratch,source,
                    new GpuTextureSubresourceCopy(first+mip,mip));
                TransitionHostResource(list,source,CopySource,0,first+mip);
            }
            TransitionHostResource(list,scratch,CopyDestination,AtlasShaderRead);
            bytes += charge;
            var result=scratch;
            scratch=0;
            return result;
        }
        finally
        {
            ReleaseHostObject(scratch);
        }
    }

    private static void PublishAtlasMip(nint queue,nint resource,uint mip)
    {
        // Full coverage and a completed fence are prerequisites. A real overwrite
        // replaces a diagnostic result for this mip, not for any other plane or mip.
        lock (TextureSubresourceWriterGate)
        {
            MarkSubmittedColorSubresources(queue,new AttachmentWrite(0,resource,mip,1,1));
            var backing=(ResourceObject*)resource;
            var key=(resource,backing->Generation);
            if (DecorationDiagnosticWriters.TryGetValue(key,out var diagnostics))
            {
                _=diagnostics.Remove(mip);
                if (diagnostics.Count==0)
                {
                    _=DecorationDiagnosticWriters.Remove(key);
                }
            }
        }
    }

    private static D3D12_SAMPLER_DESC AtlasPointSampler()
    {
        // Exact static s15, space1 in the captured root: point, wrap, LOD 0..12.
        return new D3D12_SAMPLER_DESC { Filter=0, AddressU=(D3D12_TEXTURE_ADDRESS_MODE)1, AddressV=(D3D12_TEXTURE_ADDRESS_MODE)1,
            AddressW=(D3D12_TEXTURE_ADDRESS_MODE)1, MaxAnisotropy=1, ComparisonFunc=(D3D12_COMPARISON_FUNC)1, MaxLOD=12 };
    }

    private static void RecordAtlasDraw(UtilityContext utility, ID3D12DescriptorHeap* filters, nint target,
        nuint descriptor, uint mip, D3D12_VIEWPORT viewport, RECT scissor)
    {
        ReadOnlySpan<ColorPassAttachment> attachments = [new(0, target, descriptor, mip, false)];

        RecordDecorationMaterialDraw(utility, filters, attachments, viewport, scissor, blend: false);
    }

    private static void RecordDecorationMaterialDraw(UtilityContext utility, ID3D12DescriptorHeap* filters,
        ReadOnlySpan<ColorPassAttachment> attachments, D3D12_VIEWPORT viewport, RECT scissor, bool blend)
    {
        var pipeline = blend ? DecorationBlendPipeline.Value : AtlasPipeline.Value;
        var views=(ID3D12DescriptorHeap*)utility.Heap;
        var commands=(ID3D12GraphicsCommandList*)utility.List;
        var heaps=stackalloc nint[2] { (nint)views,(nint)filters };
        commands->SetDescriptorHeaps(2,(ID3D12DescriptorHeap**)heaps);
        commands->SetGraphicsRootSignature((ID3D12RootSignature*)pipeline.Root);
        commands->SetPipelineState((ID3D12PipelineState*)pipeline.Pipeline);
        commands->SetGraphicsRootDescriptorTable(0,views->GetGPUDescriptorHandleForHeapStart());
        commands->SetGraphicsRootDescriptorTable(1,filters->GetGPUDescriptorHandleForHeapStart());
        commands->SetGraphicsRootConstantBufferView(2,((ID3D12Resource*)utility.Upload)->GetGPUVirtualAddress());
        commands->IASetPrimitiveTopology((D3D_PRIMITIVE_TOPOLOGY)4);
        commands->RSSetViewports(1,&viewport);
        commands->RSSetScissorRects(1,&scissor);
        BindColorPassAttachments(utility.List, attachments, null);
        commands->DrawInstanced(3,1,0,0);
        commands->OMSetRenderTargets(0,null,false,null);

        foreach (var attachment in attachments)
        {
            if (attachment.Host != 0)
            {
                TransitionHostResource(utility.List, attachment.Host, ColorPassTargetState, 0, attachment.Subresource);
            }
        }
    }

    private static (nint Root,nint Pipeline) CreateAtlasPipeline()
    {
        return CreateDecorationMaterialPipeline(DecorationAtlasCompiler.PixelSource, blend: false);
    }

    private static (nint Root, nint Pipeline) CreateDecorationMaterialPipeline(string pixelSource, bool blend)
    {
        var vertex=CompileHostShader(DecorationAtlasCompiler.VertexSource,"vs_5_1",Console.Error);
        var pixel=CompileHostShader(pixelSource,"ps_5_1",Console.Error);
        if (_host==null || vertex==null || pixel==null)
        {
            return default;
        }
        var ranges=stackalloc D3D12_DESCRIPTOR_RANGE1[2];
        var parameters=stackalloc D3D12_ROOT_PARAMETER1[3];
        for (var i=0;i<2;i++)
        {
            ranges[i]=new D3D12_DESCRIPTOR_RANGE1 { RangeType=(D3D12_DESCRIPTOR_RANGE_TYPE)(i==0?0:3), NumDescriptors=DecorationAtlasCompiler.DescriptorCount };
            parameters[i]=new D3D12_ROOT_PARAMETER1 { ShaderVisibility=(D3D12_SHADER_VISIBILITY)5 };
            parameters[i].Anonymous.DescriptorTable=new D3D12_ROOT_DESCRIPTOR_TABLE1 { NumDescriptorRanges=1,pDescriptorRanges=&ranges[i] };
        }
        parameters[2]=new D3D12_ROOT_PARAMETER1 { ParameterType=(D3D12_ROOT_PARAMETER_TYPE)2,ShaderVisibility=(D3D12_SHADER_VISIBILITY)5 };
        parameters[2].Anonymous.Descriptor=new D3D12_ROOT_DESCRIPTOR1 { ShaderRegister=0 };
        var signature=new D3D12_VERSIONED_ROOT_SIGNATURE_DESC { Version=(D3D_ROOT_SIGNATURE_VERSION)2 };
        signature.Anonymous.Desc_1_1=new D3D12_ROOT_SIGNATURE_DESC1 { NumParameters=3,pParameters=parameters };
        nint blob=0,errors=0;
        void* root=null;
        void* pipeline=null;
        try
        {
            CheckHostResult(SerializeRootNative(&signature,&blob,&errors),"IRX-ATLAS root serialization");
            RequireHostObject(blob,"IRX-ATLAS root blob");
            var rootBytes=ReadShaderBlob(blob,MaximumRootSignatureBytes);
            var rootId=RootSignatureId;
            fixed (byte* bytes=rootBytes)
            {
                CheckHostResult(_host->CreateRootSignature(0,bytes,(nuint)rootBytes.Length,&rootId,&root),"IRX-ATLAS native root");
            }
            RequireHostObject((nint)root,"IRX-ATLAS native root");
            fixed (byte* v=vertex)
            fixed (byte* p=pixel)
            {
                var state=CreateEntityMaskHostState((ID3D12RootSignature*)root);
                state.VS=new D3D12_SHADER_BYTECODE { pShaderBytecode=v,BytecodeLength=(nuint)vertex.Length };
                state.PS=new D3D12_SHADER_BYTECODE { pShaderBytecode=p,BytecodeLength=(nuint)pixel.Length };
                state.DSVFormat=0;
                state.DepthStencilState.DepthEnable=false;
                state.DepthStencilState.DepthWriteMask=0;
                state.DepthStencilState.StencilEnable=false;
                state.NumRenderTargets = blend ? BlendHostTargetCount : 1U;
                var secondaryBlend = state.BlendState.RenderTarget[0];
                var hole = secondaryBlend;
                hole.RenderTargetWriteMask = 0;

                for (var slot = 0; slot < D3D12.D3D12_SIMULTANEOUS_RENDER_TARGET_COUNT; slot++)
                {
                    state.RTVFormats[slot] = slot == 0 ? (DXGI_FORMAT)AtlasFormat :
                        slot < state.NumRenderTargets ? DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM : DXGI_FORMAT.DXGI_FORMAT_UNKNOWN;
                    state.BlendState.RenderTarget[slot] = slot == 0 || (blend && slot == BlendSecondaryTarget)
                        ? secondaryBlend
                        : hole;
                }

                state.BlendState.IndependentBlendEnable = blend;
                var id=PipelineId;
                CheckHostResult(_host->CreateGraphicsPipelineState(&state,&id,&pipeline),"IRX-ATLAS host PSO");
            }
            RequireHostObject((nint)pipeline,"IRX-ATLAS host PSO");
            var result=((nint)root,(nint)pipeline);
            root=pipeline=null;
            Console.Error.WriteLine($"[graphics] Decoration material host PSO created: blend={blend}.");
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
}
