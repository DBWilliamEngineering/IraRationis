// /*
//  * @file TexturedRectangle.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\TexturedRectangle.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Device.Models;
using IraRationis.Graphics.Diagnostics.Models;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Raster;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int TexturedVertexOffset = 512;

    private const int TextureTransformBytes = 64;

    private const int TextureSecondTransformOffset = 0x160;

    private const int TextureMaximumDrawBytes = 4 * 1024 * 1024;

    private const int TextureMaximumTextureBytes = 128 * 1024 * 1024;

    private const int MaximumGpuWritableBackings = 65536;

    private const int TexturePlanCacheLimit = 32;

    private static readonly ConditionalWeakTable<RecordedCommandState, Dictionary<nint, RectanglePipeline>>
        TexturedDrawPipelines =
            new();
    private static readonly ConditionalWeakTable<RecordedCommandState, Dictionary<ulong, nint>> TexturePlacedResources =
        new();

    private static readonly Lock GpuWritableBackingGate = new();

    private static readonly GpuWriteRangeHistory GpuWritableBackings = new(capacity: MaximumGpuWritableBackings);

    private static bool _gpuWritableBackingHistoryIncomplete;

    private static readonly BoundedPlanCache<TexturePlanKey, HostTextureCopy> TexturePlans
        = new(capacity: TexturePlanCacheLimit);

    private static bool RejectTexturedDraw(
        string reason)
    {
        Console.Error.WriteLine(value: $"[graphics] IRX-GFX-DRAW-R16: REFUSED: {reason}.");

        return false;
    }

    private static void MarkGpuWrite(
        nint resource,
        nint queue,
        [CallerMemberName] string operation = "")
    {
        if (!IsResource(value: resource) || queue == 0)
        {
            return;
        }

        var backing = (ResourceObject*)resource;

        if (SupportsColorSubresourceTracking(resource: backing->Description))
        {
            lock (TextureSubresourceWriterGate)
            {
                _ = ColorSubresourceWriters.Remove(key: (resource, backing->Generation));

                PublishWholeResourceWriter(
                    backing: backing,
                    queue: queue,
                    operation: operation);
            }

            return;
        }

        PublishWholeResourceWriter(
            backing: backing,
            queue: queue,
            operation: operation);
    }

    private static void PublishWholeResourceWriter(
        ResourceObject* backing,
        nint queue,
        string operation)
    {
        lock (TextureSubresourceWriterGate)
        {
            var key = ((nint)backing, backing->Generation);

            if (PendingRegionImages.ContainsKey(key: key))
            {
                Environment.FailFast(
                    message:
                    $"[graphics] incomplete region image cannot be published by {operation} without a complete-mip contract.");
            }

            _ = CompletedDepthPlanes.Remove(key: key);
            _ = CompletedStencilPlanes.Remove(key: key);

            if (TextureBackingHistory is null || !ShouldTraceTextureBacking(resource: backing))
            {
                Volatile.Write(
                    location: ref backing->HostWriterQueue,
                    value: queue);

                return;
            }

            lock (TextureBackingHistoryGate)
            {
                if (Volatile.Read(location: ref backing->HostWriterQueue) != queue)
                {
                    Volatile.Write(
                        location: ref backing->HostWriterQueue,
                        value: queue);

                    AppendTextureBackingEvent(
                        resource: backing,
                        writerQueue: queue,
                        operation: operation);
                }
            }
        }
    }

    private static nint GetResourceWriterQueue(
        nint resource)
    {
        if (!IsResource(value: resource))
        {
            return 0;
        }

        return Volatile.Read(location: ref ((ResourceObject*)resource)->HostWriterQueue);
    }

    private static void ReserveGpuWritableBacking(
        ResourceObject* resource,
        ulong bytes,
        bool force = false)
    {
        // A successful GPU copy may write a texture without RTV/UAV/DSV creation flags.
        var reserveVirtual = force
            || ((resource->Description.Flags & TextureGpuWriteFlags) != 0
                && !IsColorLutCpuTextureShape(description: resource->Description));

        var address = resource->Address;
        var added = false;

        lock (GpuWritableBackingGate)
        {
            try
            {
                // A host allocation can later be a copy destination even without write flags.
                // The new placed-buffer exclusion is deliberately broader than the old CPU-upload policy.
                ObserveMappedGpuReservation(
                    address: address,
                    bytes: bytes);

                if (!reserveVirtual)
                {
                    return;
                }

                TrackTextureGpuReservation(
                    generation: resource->Generation,
                    address: address,
                    bytes: bytes);

                added = GpuWritableBackings.TryAdd(
                    start: address,
                    bytes: bytes);

                if (!added)
                {
                    _gpuWritableBackingHistoryIncomplete = true;
                }
            }
            catch (OutOfMemoryException)
            {
                _gpuWritableBackingHistoryIncomplete = true;
                _mappedGpuReservationHistoryIncomplete = true;
                _textureReservationHistoryIncomplete = true;
            }
        }

        // Reservations, not completed writes. Include buffers and flagless forced copy destinations.
        // The existing bounded trace is optional and is never used to authorize a CPU upload.
        if (added && TextureBackingHistory is not null)
        {
            lock (TextureBackingHistoryGate)
            {
                AppendTextureBackingEvent(
                    resource: resource,
                    writerQueue: 0,
                    operation: force
                        ? "ReserveGpuWritableBacking:forced"
                        : nameof(ReserveGpuWritableBacking),
                    backingSize: bytes);
            }
        }
    }

    private static bool HasGpuWritableBackingOverlap(
        ulong address,
        ulong bytes)
    {
        // The caller already holds GpuWritableBackingGate. Binary search is O(log n).
        return GpuWritableBackings.Overlaps(
            start: address,
            bytes: bytes);
    }

    private static bool TryGetTextureSource(
        RecordedCommandState state,
        ulong handle,
        out TextureSource? source)
    {
        source = null;

        if (!TryReadMappingRecord(
                address: handle,
                result: out DescriptorToken token)
            || token.Tag != DescriptorTag
            || token.Kind is not (18 or 70))
        {
            return false;
        }

        DescriptorMetadata? record;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(
                key: token.Id,
                value: out record);
        }

        if (record == null || record.Kind != token.Kind)
        {
            return false;
        }

        var guest = record.Resource;
        var description = record.Description;

        if (record.Kind == 70)
        {
            // Placed SRVs describe memory directly: standard 56-byte resource desc,
            // ten view words followed by a 64-bit console address and extension words.
            if (record.Extra is not { Length: 56 } resourceBytes
                || description is not { Length: 64 } viewBytes
                || sizeof(ResourceDescription) != 56)
            {
                return false;
            }

            var placed = MemoryMarshal.Read<ResourceDescription>(source: resourceBytes);
            var address = BinaryPrimitives.ReadUInt64LittleEndian(source: viewBytes.AsSpan(start: 40));

            if (address == 0
                || placed.Dimension is not (1 or 3)
                || !ResourceFootprint(
                    description: placed,
                    info: out var allocation)
                || address > (ulong)nint.MaxValue
                || allocation.Size > (ulong)nint.MaxValue - address)
            {
                return false;
            }

            var cache = TexturePlacedResources.GetOrCreateValue(key: state);

            if (!cache.TryGetValue(
                    key: token.Id,
                    value: out guest))
            {
                foreach (var candidate in state.Owned)
                {
                    if (IsResource(value: candidate))
                    {
                        var existing = (ResourceObject*)candidate;

                        if (existing->Address == address
                            && existing->Description.Dimension == placed.Dimension
                            && existing->Description.Width == placed.Width
                            && existing->Description.Height == placed.Height
                            && existing->Description.Format == placed.Format
                            && existing->Description.Layout == placed.Layout
                            && existing->Description.MipLevels == placed.MipLevels
                            && existing->Description.Flags == placed.Flags
                            && existing->Description.DepthOrArraySize == placed.DepthOrArraySize
                            && existing->Description.SampleCount == placed.SampleCount)
                        {
                            guest = candidate;

                            break;
                        }
                    }
                }

                if (guest == 0)
                {
                    var iid = ResourceId;
                    var properties = new GraphicsHeapProperties { Kind = 1, CreationNodes = 1, VisibleNodes = 1 };

                    var resultCode = NewResource(
                        description: placed,
                        properties: properties,
                        flags: 0,
                        address: address,
                        heap: 0,
                        owned: 0,
                        iid: &iid,
                        output: &guest);

                    if (resultCode < 0 || guest == 0)
                    {
                        return false;
                    }

                    state.RetainObject(value: guest);

                    _ = Drop(value: guest);
                }

                cache.Add(
                    key: token.Id,
                    value: guest);
            }

            description = viewBytes
                .AsSpan(
                    start: 0,
                    length: 40)
                .ToArray();
        }

        if (!IsResource(value: guest)
            || (record.Kind == 18 && ((ResourceObject*)guest)->Generation != record.ResourceGeneration))
        {
            return false;
        }

        source = new TextureSource(
            Handle: handle,
            Token: token.Id,
            Kind: token.Kind,
            Resource: guest,
            Generation: ((ResourceObject*)guest)->Generation,
            Description: description);

        return true;
    }

    private static void WriteTextureTableEvidence(
        TextWriter report,
        ulong table)
    {
        if (table is 0 or > ulong.MaxValue - 80)
        {
            return;
        }

        for (var offset = 0; offset <= 64; offset += 32)
        {
            if (!TryReadMappingRecord(
                    address: table + (ulong)offset,
                    result: out DescriptorToken token))
            {
                report.WriteLine(value: $"[graphics] R16 table+{offset}: unreadable.");

                continue;
            }

            if (token.Tag == ConstantTag)
            {
                report.WriteLine(value: $"[graphics] R16 table+{offset}: CBV size={token.Kind}.");

                continue;
            }

            DescriptorMetadata? metadata = null;

            if (token.Tag == DescriptorTag)
            {
                lock (DescriptorGate)
                {
                    _ = DescriptorRecords.TryGetValue(
                        key: token.Id,
                        value: out metadata);
                }
            }

            report.WriteLine(
                value:
                $"[graphics] R16 table+{offset}: tag=0x{token.Tag:X}, kind={token.Kind}, descriptor={token.Id}, metadata={metadata != null}.");

            if (metadata?.Description is { Length: >= 40 } view)
            {
                report.WriteLine(
                    value:
                    $"[graphics] R16 view: format={ReadDescriptorUInt32(bytes: view, offset: 0)}, dimension={ReadDescriptorUInt32(bytes: view, offset: 4)}, words4..8={ReadDescriptorUInt32(bytes: view, offset: 16)},{ReadDescriptorUInt32(bytes: view, offset: 20)},{ReadDescriptorUInt32(bytes: view, offset: 24)},{ReadDescriptorUInt32(bytes: view, offset: 28)},{ReadDescriptorUInt32(bytes: view, offset: 32)}.");
            }

            if (metadata?.Extra is { Length: 56 } extra)
            {
                var desc = MemoryMarshal.Read<ResourceDescription>(source: extra);

                report.WriteLine(
                    value:
                    $"[graphics] R16 placed: dimension={desc.Dimension}, width={desc.Width}, height={desc.Height}, format={desc.Format}, layout=0x{desc.Layout:X}, flags=0x{desc.Flags:X}.");
            }
        }
    }

    private static bool IsTextureSourceCurrent(
        TextureSource source)
    {
        return TryReadMappingRecord(
                address: source.Handle,
                result: out DescriptorToken token)
            && token.Tag == DescriptorTag
            && token.Kind == source.Kind
            && token.Id == source.Token
            && IsResource(value: source.Resource)
            && ((ResourceObject*)source.Resource)->Generation == source.Generation;
    }

    private static uint ReadDescriptorUInt32(
        ReadOnlySpan<byte> bytes,
        int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[offset..]);
    }

    private static bool TryGetTextureBuffer(
        TextureSource source,
        out ulong address)
    {
        address = 0;

        if (!IsResource(value: source.Resource))
        {
            return false;
        }

        var resource = (ResourceObject*)source.Resource;

        if (resource->Description.Dimension != 1
            || resource->HostResource != 0
            || resource->Address == 0
            || source.Description is not { Length: 40 } bytes
            || ReadDescriptorUInt32(
                bytes: bytes,
                offset: 4)
            != 1)
        {
            return false;
        }

        var format = ReadDescriptorUInt32(
            bytes: bytes,
            offset: 0);

        var stride = ReadDescriptorUInt32(
            bytes: bytes,
            offset: 28);

        var flags = ReadDescriptorUInt32(
            bytes: bytes,
            offset: 32);

        var unit = format switch
        {
            0 when flags == 0 && stride >= 4 => stride,
            39 when flags == 1 && stride == 0 => 4U,
            2 when flags == 0 && stride == 0 => 16U,
            6 when flags == 0 && stride == 0 => 12U,
            16 when flags == 0 && stride == 0 => 8U,
            41 or 42 when flags == 0 && stride == 0 => 4U,
            var _ => 0U
        };

        var first = BinaryPrimitives.ReadUInt64LittleEndian(source: bytes.AsSpan(start: 16));

        var count = ReadDescriptorUInt32(
            bytes: bytes,
            offset: 24);

        if (unit == 0 || first > ulong.MaxValue / unit || (ulong)count * unit < TextureTransformBytes)
        {
            return false;
        }

        var offset = first * unit;

        if (offset > resource->Description.Width
            || TextureTransformBytes > resource->Description.Width - offset
            || offset > ulong.MaxValue - resource->Address)
        {
            return false;
        }

        address = resource->Address + offset;

        return true;
    }

    private static bool TryGetTextureView(
        TextureSource source,
        out uint viewFormat)
    {
        viewFormat = 0;

        var resource = (ResourceObject*)source.Resource;
        var description = resource->Description;

        if (description.Dimension != 3
            || description.DepthOrArraySize != 1
            || description.SampleCount != 1
            || description.MipLevels is 0 or > 16
            || description.Width is 0 or > 16384
            || description.Height is 0 or > 16384
            || (description.Flags & 8U) != 0)
        {
            return false;
        }

        viewFormat = description.Format;

        if (source.Description is { } bytes)
        {
            if (bytes.Length != 40
                || ReadDescriptorUInt32(
                    bytes: bytes,
                    offset: 4)
                != 4
                || ReadDescriptorUInt32(
                    bytes: bytes,
                    offset: 24)
                != 0
                || ReadDescriptorUInt32(
                    bytes: bytes,
                    offset: 16)
                >= description.MipLevels
                || ReadDescriptorUInt32(
                    bytes: bytes,
                    offset: 20)
                == 0
                || (ReadDescriptorUInt32(
                        bytes: bytes,
                        offset: 20)
                    != uint.MaxValue
                    && ReadDescriptorUInt32(
                        bytes: bytes,
                        offset: 20)
                    > description.MipLevels
                    - ReadDescriptorUInt32(
                        bytes: bytes,
                        offset: 16)))
            {
                return false;
            }

            viewFormat = ReadDescriptorUInt32(
                bytes: bytes,
                offset: 0);

            if (!HostTextureViewFormats.IsSampledCompatible(
                    guest: description,
                    format: viewFormat)
                || !HostTextureViewFormats.IsComponentMapping(
                    mapping: ReadDescriptorUInt32(
                        bytes: bytes,
                        offset: 8)))
            {
                return false;
            }
        }

        // Integer, depth and planar views need distinct shader contracts.
        return HostTextureViewFormats.IsSampledColorFormat(format: viewFormat);
    }

    private static byte[]? SerializeTextureRoot(
        TextWriter report)
    {
        var parameters = stackalloc D3D12_ROOT_PARAMETER1[3];

        for (var index = 0; index < 2; index++)
        {
            parameters[index] = new D3D12_ROOT_PARAMETER1
            {
                ParameterType = (D3D12_ROOT_PARAMETER_TYPE)2,
                ShaderVisibility = (D3D12_SHADER_VISIBILITY)1
            };

            parameters[index].Anonymous.Descriptor = new D3D12_ROOT_DESCRIPTOR1 { ShaderRegister = (uint)index };
        }

        var range = new D3D12_DESCRIPTOR_RANGE1
        {
            RangeType = 0,
            NumDescriptors = 1,
            BaseShaderRegister = 0,
            OffsetInDescriptorsFromTableStart = 0
        };

        parameters[2] = new D3D12_ROOT_PARAMETER1
        {
            ParameterType = 0,
            ShaderVisibility = (D3D12_SHADER_VISIBILITY)5
        };

        parameters[2].Anonymous.DescriptorTable = new D3D12_ROOT_DESCRIPTOR_TABLE1
        {
            NumDescriptorRanges = 1,
            pDescriptorRanges = &range
        };

        // Native immediate sampler words: 00000400 00c00000 18f00000 00000000.
        // Wrap, anisotropic filtering (4x), mip linear, LOD 0..12, zero bias.
        var sampler = new D3D12_STATIC_SAMPLER_DESC
        {
            Filter = (D3D12_FILTER)0x55,
            AddressU = (D3D12_TEXTURE_ADDRESS_MODE)1,
            AddressV = (D3D12_TEXTURE_ADDRESS_MODE)1,
            AddressW = (D3D12_TEXTURE_ADDRESS_MODE)1,
            MaxAnisotropy = 4,
            ComparisonFunc = (D3D12_COMPARISON_FUNC)1,
            MinLOD = 0,
            MaxLOD = 12,
            ShaderVisibility = (D3D12_SHADER_VISIBILITY)5
        };

        var description = new D3D12_VERSIONED_ROOT_SIGNATURE_DESC { Version = (D3D_ROOT_SIGNATURE_VERSION)2 };

        description.Anonymous.Desc_1_1 = new D3D12_ROOT_SIGNATURE_DESC1
        {
            NumParameters = 3,
            pParameters = parameters,
            NumStaticSamplers = 1,
            pStaticSamplers = &sampler,
            Flags = (D3D12_ROOT_SIGNATURE_FLAGS)1
        };

        nint blob = 0, errors = 0;

        try
        {
            var resultCode = SerializeWorkbenchRoot(
                description: &description,
                blob: &blob,
                errors: &errors);

            report.WriteLine(value: $"[graphics] R16 root serialization HRESULT=0x{resultCode:X8}.");

            if (errors != 0)
            {
                report.WriteLine(
                    value: Encoding
                        .UTF8.GetString(
                            bytes: ReadShaderBlob(
                                blob: errors,
                                limit: 1024 * 1024))
                        .TrimEnd(trimChar: '\0'));
            }

            return resultCode >= 0 && blob != 0
                ? ReadShaderBlob(
                    blob: blob,
                    limit: 1024 * 1024)
                : null;
        }
        finally
        {
            if (errors != 0)
            {
                _ = HostRelease(value: errors);
            }

            if (blob != 0)
            {
                _ = HostRelease(value: blob);
            }
        }
    }

    private static RectanglePipeline? GetTexturedPipeline(
        RecordedCommandState state,
        GraphicsPipelineMetadata metadata,
        uint stride)
    {
        if (metadata.Root != state.Graphics.Signature
            || !IsRootSignature(value: metadata.Root)
            || !metadata.CompleteStream
            || !metadata.IsStream
            || metadata.Shaders.Count != 2
            || !TryNormalizeRectangleLayout(
                input: metadata.InputLayout,
                stride: stride,
                elements: out var elements)
            || !elements.Any(
                predicate: static e => e.Name.Equals(
                        value: "POSITION",
                        comparisonType: StringComparison.OrdinalIgnoreCase)
                    && e.Format == 6)
            || !elements.Any(
                predicate: static e => e.Name.Equals(
                        value: "COLOR",
                        comparisonType: StringComparison.OrdinalIgnoreCase)
                    && e.Format == 28)
            || !elements.Any(
                predicate: static e => e.Name.Equals(
                        value: "TEXCOORD",
                        comparisonType: StringComparison.OrdinalIgnoreCase)
                    && e.Format == 16))
        {
            _ = RejectTexturedDraw(reason: "unsupported input-layout or pipeline shape");

            return null;
        }

        var cache = TexturedDrawPipelines.GetOrCreateValue(key: state);

        if (cache.TryGetValue(
                key: state.Pipeline,
                value: out var cached))
        {
            return cached;
        }

        var vertex = metadata.Shaders.SingleOrDefault(predicate: static shader => shader.Stage == 1);
        var pixel = metadata.Shaders.SingleOrDefault(predicate: static shader => shader.Stage == 2);
        var depth = metadata.State.SingleOrDefault(predicate: static record => record.Kind == 21);
        var depthFormat = metadata.State.SingleOrDefault(predicate: static record => record.Kind == 16);

        if (vertex == null
            || pixel == null
            || depth == null
            || depthFormat == null
            || depth.Bytes.Length != 64
            || ReadDescriptorUInt32(
                bytes: depth.Bytes,
                offset: 4)
            != 0
            || ReadDescriptorUInt32(
                bytes: depth.Bytes,
                offset: 16)
            != 0
            || ReadDescriptorUInt32(
                bytes: depth.Bytes,
                offset: 56)
            != 0
            || depthFormat.Bytes.Length != 8
            || ReadDescriptorUInt32(
                bytes: depthFormat.Bytes,
                offset: 4)
            != 0)
        {
            _ = RejectTexturedDraw(
                reason: "textured pipeline requires disabled depth and stencil and UNKNOWN DSV format");

            return null;
        }

        if (SharedTexturedPipelines.Acquire(
                metadata: metadata,
                state: state) is { } shared)
        {
            cache.Add(
                key: state.Pipeline,
                value: shared);

            return shared;
        }

        void* root = null;

        nint pipeline = 0;

        try
        {
            var pair = Rdna2RectangleCompiler.TranslateTextured(
                vertex: vertex.Container.Bytes,
                pixel: pixel.Container.Bytes,
                root: RootSignatureBlob(value: metadata.Root)
                    .ToArray());

            var report = Console.Error;

            report.WriteLine(
                value:
                "[graphics] IRX-GFX-SHADER-R16: recognized two-transform IA rectangle and sampled-color export.");

            var vertexShader = CompileHostShader(
                source: pair.VertexSource,
                profile: "vs_5_1",
                report: report);

            var geometryShader = CompileHostShader(
                source: pair.GeometrySource,
                profile: "gs_5_1",
                report: report);

            var pixelShader = CompileHostShader(
                source: pair.PixelSource,
                profile: "ps_5_1",
                report: report);

            var blob = SerializeTextureRoot(report: report);

            if (vertexShader == null || geometryShader == null || pixelShader == null || blob == null)
            {
                return null;
            }

            var iid = RootSignatureId;

            fixed (byte* bytes = blob)
            {
                var resultCode = CreateWorkbenchRootSignature(
                    nodes: 0,
                    data: bytes,
                    size: (nuint)blob.Length,
                    iid: &iid,
                    root: &root);

                if (resultCode < 0 || root == null)
                {
                    _ = RejectTexturedDraw(reason: $"host root creation HRESULT=0x{resultCode:X8}");

                    return null;
                }
            }

            var native = stackalloc NativeVertexInputElement[3];

            fixed (byte* position = "POSITION\0"u8)
            {
                fixed (byte* color = "COLOR\0"u8)
                {
                    fixed (byte* textureCoordinateSemantic = "TEXCOORD\0"u8)
                    {
                        for (var index = 0; index < elements.Length; index++)
                        {
                            var element = elements[index];

                            native[index] = new NativeVertexInputElement
                            {
                                Name = element.Name.ToUpperInvariant() switch
                                {
                                    "POSITION" => (nint)position,
                                    "COLOR" => (nint)color,
                                    var _ => (nint)textureCoordinateSemantic
                                },
                                Index = element.Index,
                                Format = element.Format,
                                Slot = element.Slot,
                                Offset = element.Offset,
                                Class = element.Class,
                                Step = element.Step
                            };
                        }

                        pipeline = CreatePipelineCandidate(
                            root: root,
                            vertexShader: vertexShader,
                            pixelShader: pixelShader,
                            pipeline: metadata,
                            report: report,
                            geometryShader: geometryShader,
                            inputElements: native,
                            inputCount: (uint)elements.Length);
                    }
                }
            }

            if (pipeline == 0)
            {
                return null;
            }

            var result = new RectanglePipeline(
                Root: (nint)root,
                Pipeline: pipeline,
                Elements: elements);

            state.HostViews.Add(item: (nint)root);

            root = null;

            state.HostViews.Add(item: pipeline);

            pipeline = 0;

            cache.Add(
                key: state.Pipeline,
                value: result);

            SharedTexturedPipelines.Publish(
                metadata: metadata,
                value: result);

            return result;
        }
        catch (Exception exception) when (exception is InvalidDataException
                                              or ArgumentException
                                              or NotSupportedException
                                              or OverflowException
                                              or DllNotFoundException
                                              or EntryPointNotFoundException)
        {
            _ = RejectTexturedDraw(reason: exception.Message);

            return null;
        }
        finally
        {
            if (pipeline != 0)
            {
                _ = HostRelease(value: pipeline);
            }

            if (root != null)
            {
                _ = HostRelease(value: (nint)root);
            }
        }
    }

    private static bool TryRecordTexturedGuestDraw(
        nint self,
        uint vertices,
        uint instances,
        uint first,
        uint firstInstance)
    {
        using var stageTiming = BeginTiming(stage: GraphicsStage.RecordTexture);

        var state = StateFor(self: self);

        GraphicsPipelineMetadata? metadata;

        lock (PipelineGate)
        {
            _ = GraphicsPipelines.TryGetValue(
                key: state.Pipeline,
                value: out metadata);
        }

        // Select by native stage contract, not by topology alone. Existing R14 remains available.
        if (metadata == null
            || !metadata.Shaders.Any(
                predicate: static shader => shader.Stage == 1
                    && shader.Hash
                    == "C65EB8C9AF8FCF7389A20872BA42EB1357CCC92A5AE5BB71842CED435741FDB4")
            || !metadata.Shaders.Any(
                predicate: static shader => shader.Stage == 2
                    && shader.Hash
                    == "5CD73CC975D0976DA64F3B1A1E882E49BC99C064DB540FABB4EB1BB8614CFE9F"))
        {
            return false;
        }

        if (!ExecuteGuestVertexFetch
            || _host == null
            || Host(value: self) == 0
            || *(uint*)(self + 0x10) != 0
            || vertices == 0
            || vertices % 3 != 0
            || instances != 1
            || firstInstance != 0
            || state.Topology != RectangleRectangleTopology
            || state.Viewports is not { Length: 1 }
            || state.Scissors is not { Length: 1 }
            || state.Targets.Length != 1
            || state.Depth.HasValue
            || state.Vertices.Count != 1
            || !state.Vertices.TryGetValue(
                key: 0,
                value: out var vertex)
            || state.Graphics.Tables.Count != 1
            || !state.Graphics.Tables.TryGetValue(
                key: 0,
                value: out var table)
            || state.Graphics.Views.Count != 0
            || state.Graphics.Constants.Count != 0)
        {
            return RejectTexturedDraw(reason: "unsupported textured rectangle draw/binding shape");
        }

        var stride = vertex.FormatOrStride;
        var start = (ulong)first * stride;
        var bytes = (ulong)vertices * stride;

        if (stride is 0 or > 256
            || vertex.Address == 0
            || start > vertex.Size
            || bytes > vertex.Size - start
            || start > ulong.MaxValue - vertex.Address
            || bytes > TextureMaximumDrawBytes
            || table == 0
            || table > ulong.MaxValue - 80
            || state.MemoryBoundaries.Count > MaximumMemoryOperations - 2
            || state.HostViews.Count > MaximumCommandHostViews - 5
            || state.UploadBytes > UploadBudget - (bytes + TexturedVertexOffset))
        {
            return RejectTexturedDraw(reason: "vertex extent or command budget invalid");
        }

        var translated = GetTexturedPipeline(
            state: state,
            metadata: metadata,
            stride: stride);

        if (translated == null)
        {
            return RejectTexturedDraw(reason: "textured host pipeline unavailable");
        }

        if (!TryGetTextureSource(
                state: state,
                handle: table,
                source: out var transform)
            || transform == null
            || !TryGetTextureBuffer(
                source: transform,
                address: out var _)
            || !TryGetTextureSource(
                state: state,
                handle: table + 32,
                source: out var texture)
            || texture == null
            || !TryGetTextureView(
                source: texture,
                viewFormat: out var format))
        {
            WriteTextureTableEvidence(
                report: Console.Error,
                table: table);

            return RejectTexturedDraw(reason: "expected live buffer SRV at table+0 and Texture2D SRV at table+32");
        }

        state.RetainObject(value: transform.Resource);

        state.RetainObject(value: texture.Resource);

        if (MaterializeHostResource(
                value: texture.Resource,
                host: out var textureHost)
            < 0
            || textureHost == 0
            || !TryResolveClear(
                self: self,
                handle: state.Targets[0],
                kind: 20,
                host: out var color,
                cpuHandle: out var rtv,
                viewFormat: out var colorFormat,
                guestResource: out var target)
            || colorFormat != 28
            || color == textureHost)
        {
            return RejectTexturedDraw(reason: "unsupported texture/RTV or read-write alias");
        }

        var resource = (ResourceObject*)texture.Resource;

        TraceGraphicsSuccess(
            message: $"[graphics] R16 texture: {resource->Description.Width}x{resource->Description.Height}, "
            + $"format={format}, layout=0x{resource->Description.Layout:X}, mips={resource->Description.MipLevels}; descriptor={texture.Token}.");

        var capacity = checked((int)bytes + TexturedVertexOffset);

        nint upload = 0, heap = 0;

        try
        {
            var heapDescription = new DescriptorHeapDescription { Kind = 0, Count = 1, Flags = 1 };
            var heapId = DescriptorHeapId;
            var hostDevice = (nint)_host;

            var resultCode =
                ((delegate* unmanaged[Stdcall]<nint, DescriptorHeapDescription*, Guid*, nint*, int>)Slot(
                    value: hostDevice,
                    index: 14))(
                    hostDevice,
                    &heapDescription,
                    &heapId,
                    &heap);

            if (resultCode < 0 || heap == 0)
            {
                return RejectTexturedDraw(reason: $"shader-visible heap HRESULT=0x{resultCode:X8}");
            }

            var cpu = ((ID3D12DescriptorHeap*)heap)->GetCPUDescriptorHandleForHeapStart();
            var gpuDescriptor = ((ID3D12DescriptorHeap*)heap)->GetGPUDescriptorHandleForHeapStart();

            WriteHostTextureShaderView(
                source: texture,
                host: textureHost,
                handle: cpu);

            resultCode = CreateHostResource(
                description: HostBufferDescription(bytes: (ulong)capacity),
                heapKind: 2,
                state: GenericRead,
                output: &upload);

            if (resultCode < 0 || upload == 0)
            {
                return RejectTexturedDraw(reason: $"vertex/transform upload HRESULT=0x{resultCode:X8}");
            }

            var gpu = ((ID3D12Resource*)upload)->GetGPUVirtualAddress();

            if (gpu == 0 || (gpu & 255UL) != 0 || gpuDescriptor.ptr == 0)
            {
                return RejectTexturedDraw(reason: "invalid native binding addresses");
            }

            var deferred = new TexturedDrawUpload(
                transform: transform,
                texture: texture,
                table: table,
                vertex: vertex.Address + start,
                vertexBytes: (int)bytes,
                capacity: capacity,
                host: upload,
                textureHost: textureHost,
                target: target);

            state.HostViews.Add(item: upload);

            upload = 0;

            state.HostViews.Add(item: heap);

            var nativeHeap = (ID3D12DescriptorHeap*)heap;

            heap = 0;

            state.UploadBytes += (ulong)capacity;

            SealMemoryBoundary(
                self: self,
                state: state,
                write: null,
                wait: null,
                textured: new TexturedDrawBoundary(
                    Upload: deferred,
                    Complete: false));

            var list = Host(value: self);
            var commands = (ID3D12GraphicsCommandList*)list;

            var vertexBufferView = new D3D12_VERTEX_BUFFER_VIEW
            {
                BufferLocation = gpu + TexturedVertexOffset,
                SizeInBytes = (uint)bytes,
                StrideInBytes = stride
            };

            var colorView = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = rtv };

            TransitionHostResource(
                list: list,
                resource: color,
                before: 0,
                after: 4);

            TransitionHostResource(
                list: list,
                resource: textureHost,
                before: 0,
                after: 0x80);

            commands->SetDescriptorHeaps(
                NumDescriptorHeaps: 1,
                ppDescriptorHeaps: &nativeHeap);

            commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)translated.Pipeline);

            commands->SetGraphicsRootSignature(pRootSignature: (ID3D12RootSignature*)translated.Root);

            commands->SetGraphicsRootConstantBufferView(
                RootParameterIndex: 0,
                BufferLocation: gpu);

            commands->SetGraphicsRootConstantBufferView(
                RootParameterIndex: 1,
                BufferLocation: gpu + 256);

            commands->SetGraphicsRootDescriptorTable(
                RootParameterIndex: 2,
                BaseDescriptor: gpuDescriptor);

            commands->IASetVertexBuffers(
                StartSlot: 0,
                NumViews: 1,
                pViews: &vertexBufferView);

            commands->OMSetRenderTargets(
                NumRenderTargetDescriptors: 1,
                pRenderTargetDescriptors: &colorView,
                RTsSingleHandleToDescriptorRange: false,
                pDepthStencilDescriptor: null);

            RecordHostGpuCommand(
                self: self,
                operation: "R16 textured rectangle DrawInstanced");

            commands->DrawInstanced(
                VertexCountPerInstance: vertices,
                InstanceCount: instances,
                StartVertexLocation: 0,
                StartInstanceLocation: firstInstance);

            commands->OMSetRenderTargets(
                NumRenderTargetDescriptors: 0,
                pRenderTargetDescriptors: null,
                RTsSingleHandleToDescriptorRange: false,
                pDepthStencilDescriptor: null);

            TransitionHostResource(
                list: list,
                resource: textureHost,
                before: 0x80,
                after: 0);

            TransitionHostResource(
                list: list,
                resource: color,
                before: 4,
                after: 0);

            SealMemoryBoundary(
                self: self,
                state: state,
                write: null,
                wait: null,
                textured: new TexturedDrawBoundary(
                    Upload: deferred,
                    Complete: true));

            TraceGraphicsSuccess(
                message: "[graphics] IRX-GFX-DRAW-R16: RECORDED textured guest rectangle; awaiting submission.");

            return true;
        }
        finally
        {
            if (upload != 0)
            {
                _ = HostRelease(value: upload);
            }

            if (heap != 0)
            {
                _ = HostRelease(value: heap);
            }
        }
    }

    private static void ExecuteTexturedDrawBoundary(
        nint queue,
        TexturedDrawBoundary boundary,
        OrderedTextureUploads? ordered = null)
    {
        using var stageTiming = BeginTiming(stage: GraphicsStage.ExecuteTexture);

        var upload = boundary.Upload;

        if (boundary.Complete)
        {
            if (CompleteSkippedDeferredDraw(phase: ref upload.Phase))
            {
                return;
            }

            if (Interlocked.CompareExchange(
                    location1: ref upload.Phase,
                    value: 2,
                    comparand: 1)
                != 1)
            {
                Environment.FailFast(message: "[graphics] R16 completion without preparation.");
            }

            MarkGpuWrite(
                resource: upload.Target,
                queue: queue);

            Interlocked.Increment(location: ref _draws);

            TraceGraphicsSuccess(message: "[graphics] IRX-GFX-DRAW-R16: GPU COMPLETED textured guest rectangle.");

            TraceColor(
                queue: queue,
                target: upload.Target,
                stage: "R16-output");

            PreviewCompletedTextureDraw(
                queue: queue,
                target: upload.Target);

            return;
        }

        if (Interlocked.CompareExchange(
                location1: ref upload.Phase,
                value: 1,
                comparand: 0)
            != 0)
        {
            Environment.FailFast(message: "[graphics] R16 experimental draw requires list reset before resubmission.");
        }

        ulong transform = 0;

        if (!IsTextureSourceCurrent(source: upload.Transform)
            || !IsTextureSourceCurrent(source: upload.Texture)
            || !TryGetTextureBuffer(
                source: upload.Transform,
                address: out transform))
        {
            RefuseDeferredDraw(reason: "R16 source SRV changed or buffer unavailable at submission.");
        }

        Span<byte> token = stackalloc byte[16];
        Span<byte> recheck = stackalloc byte[16];

        if (!TryReadGuestMemory(
                address: upload.Table + 64,
                destination: token)
            || ReadDescriptorUInt32(
                bytes: token,
                offset: 0)
            != ConstantTag
            || ReadDescriptorUInt32(
                bytes: token,
                offset: 4)
            < TextureSecondTransformOffset + TextureTransformBytes)
        {
            RefuseDeferredDraw(reason: "R16 table+64 must contain a CBV covering bytes 0x160..0x19f.");
        }

        var constants = BinaryPrimitives.ReadUInt64LittleEndian(source: token[8..]);
        var rented = ArrayPool<byte>.Shared.Rent(minimumLength: upload.Capacity);

        try
        {
            var snapshot = rented.AsSpan(
                start: 0,
                length: upload.Capacity);

            snapshot.Clear();

            if (constants == 0
                || constants > ulong.MaxValue - TextureSecondTransformOffset
                || !TryReadGuestMemory(
                    address: transform,
                    destination: snapshot[..TextureTransformBytes])
                || !TryReadGuestMemory(
                    address: constants + TextureSecondTransformOffset,
                    destination: snapshot.Slice(
                        start: 256,
                        length: TextureTransformBytes))
                || !TryReadGuestMemory(
                    address: upload.Vertex,
                    destination: snapshot.Slice(
                        start: TexturedVertexOffset,
                        length: upload.VertexBytes))
                || !TryReadGuestMemory(
                    address: upload.Table + 64,
                    destination: recheck)
                || !token.SequenceEqual(other: recheck)
                || !IsTextureSourceCurrent(source: upload.Transform)
                || !IsTextureSourceCurrent(source: upload.Texture))
            {
                RefuseDeferredDraw(reason: "R16 unreadable or changed vertex/transform data at submission.");
            }

            var noRead = default(HostRange);

            void* mapped = null;

            CheckHostResult(
                resultCode: ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(
                    value: upload.Host,
                    index: 8))(
                    upload.Host,
                    0,
                    &noRead,
                    &mapped),
                operation: "R16 map draw upload");

            if (mapped == null)
            {
                Environment.FailFast(message: "[graphics] R16 draw upload mapping returned null.");
            }

            var written = new HostRange { End = (nuint)upload.Capacity };

            try
            {
                snapshot.CopyTo(
                    destination: new Span<byte>(
                        pointer: mapped,
                        length: upload.Capacity));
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
            ArrayPool<byte>.Shared.Return(array: rented);
        }

        var writer = GetResourceWriterQueue(resource: upload.Texture.Resource);

        if (writer == 0)
        {
            if (!UploadTextureTexture(
                    queue: queue,
                    guest: upload.Texture.Resource,
                    host: upload.TextureHost,
                    failure: out var _,
                    ordered: ordered))
            {
                RefuseDeferredDraw(reason: "R16 texture upload refused; inspect layout/source diagnostic.");
            }
        }
        else if (writer != queue)
        {
            RefuseDeferredDraw(reason: "R16 texture was GPU-written on another queue; coherence not established.");
        }
        else
        {
            TraceGraphicsSuccess(
                message:
                "[graphics] R16 sampling prior same-queue GPU-written texture (guest alias writes untracked).");
        }

        TraceColor(
            queue: queue,
            target: upload.Texture.Resource,
            stage: "R16-texture-input",
            cpuUploadCompleted: writer == 0);

        TraceGraphicsSuccess(
            message:
            $"[graphics] IRX-GFX-DRAW-R16: UPLOADED {upload.VertexBytes} vertex bytes and two transform blocks.");
    }

    private static bool TryPlanTextureTexture(
        ResourceDescription description,
        out HostTextureCopy? plan)
    {
        var key = new TexturePlanKey(
            Dimension: description.Dimension,
            Alignment: description.Alignment,
            Width: description.Width,
            Height: description.Height,
            Slices: description.DepthOrArraySize,
            Mips: description.MipLevels,
            Format: description.Format,
            Samples: description.SampleCount,
            Quality: description.SampleQuality,
            Layout: description.Layout,
            Flags: description.Flags);

        if (TexturePlans.TryGet(
                key: key,
                plan: out plan))
        {
            return true;
        }

        if (!TryCreateTexturePlan(
                description: description,
                plan: out plan)
            || plan == null)
        {
            return false;
        }

        // Bound the retained arrays; larger and unusually deep layouts remain uncached.
        if (description.Width <= 4096 && description.Height <= 4096 && plan.Pitches.Length <= 256)
        {
            // Publish a single canonical plan if two recording lanes raced to
            // build it. Evict one cold entry, not every live geometry cache key.
            plan = TexturePlans.Publish(
                key: key,
                candidate: plan);
        }

        return true;
    }

    private static bool TryCreateTexturePlan(
        ResourceDescription description,
        out HostTextureCopy? plan)
    {
        plan = null;

        if (!TextureFootprintCalculator.TryCreate(
                description: description,
                texture: out var layout)
            || layout.Planes.Length != 1
            || layout.Size == 0
            || layout.Size > TextureMaximumTextureBytes)
        {
            return false;
        }

        var plane = layout.Planes[0];

        if (!plane.Addressable
            || plane.Thick
            || plane.Slices == 0
            || plane.Slices > 2048
            || plane.Mips.Length != description.MipLevels
            || plane.Slices != description.DepthOrArraySize)
        {
            return false;
        }

        var subresources = checked(plane.Mips.Length * (int)plane.Slices);
        var pitches = new uint[subresources];
        var offsets = new ulong[subresources];

        ulong bytes = 0;

        for (var index = 0; index < pitches.Length; index++)
        {
            var mip = plane.Mips[index % plane.Mips.Length];

            if (mip.Depth != 1 || mip.Width == 0 || mip.Height == 0)
            {
                return false;
            }

            var pitch = ((ulong)mip.Width * plane.Bytes + 255) & ~255UL;
            var offset = (bytes + 511) & ~511UL;

            bytes = offset + pitch * mip.Height;

            if (bytes > TextureMaximumTextureBytes)
            {
                return false;
            }

            pitches[index] = (uint)pitch;

            offsets[index] = offset;
        }

        var columns = new ulong[plane.Mips.Length][];
        var patterns = plane.Patterns();

        for (var index = 0; index < columns.Length; index++)
        {
            var mip = plane.Mips[index];

            var values = plane.Mode == 0
                ? Array.Empty<ulong>()
                : new ulong[mip.Width];

            for (var x = 0U; x < values.Length; x++)
            {
                var tx = x + mip.TailX;
                values[x] = (tx / plane.TileWidth * plane.Alignment) | patterns[0][tx % plane.TileWidth];
            }

            columns[index] = values;
        }

        plan = new HostTextureCopy(
            Layout: layout,
            Bytes: bytes,
            Pitches: pitches,
            Offsets: offsets,
            Columns: columns);

        return true;
    }

    private static bool DetileTextureTexture(
        HostTextureCopy plan,
        ReadOnlySpan<byte> source,
        Span<byte> destination,
        TextureUploadSelection? selection = null)
    {
        using var timing = BeginTiming(stage: GraphicsStage.DetileTexture);
        var plane = plan.Layout.Planes[0];

        if ((ulong)source.Length < plan.Layout.Size
            || (ulong)destination.Length < plan.Bytes
            || (selection is { } selected && !selected.Valid(plan: plan)))
        {
            return false;
        }

        var patterns = plane.Patterns();

        for (var index = 0; index < plan.Pitches.Length; index++)
        {
            if (selection is { } range
                && !range.Contains(
                    index: index,
                    levels: plane.Mips.Length))
            {
                continue;
            }

            var mip = plane.Mips[index % plane.Mips.Length];
            var sliceOffset = (ulong)(index / plane.Mips.Length) * plane.SliceSize;

            var activeRowBytes = (ulong)mip.Width * plane.Bytes;

            if (plane.Mode == 0
                && activeRowBytes == (ulong)mip.Pitch * plane.Bytes
                && activeRowBytes == plan.Pitches[index])
            {
                var from = plane.Offset + sliceOffset + mip.Offset;
                var bytes = activeRowBytes * mip.Height;

                if (from > (ulong)source.Length
                    || bytes > (ulong)source.Length - from
                    || plan.Offsets[index] > (ulong)destination.Length
                    || bytes > (ulong)destination.Length - plan.Offsets[index])
                {
                    return false;
                }

                source
                    .Slice(
                        start: (int)from,
                        length: (int)bytes)
                    .CopyTo(
                        destination: destination.Slice(
                            start: (int)plan.Offsets[index],
                            length: (int)bytes));

                continue;
            }

            var xOffsets = plan.Columns[index % plane.Mips.Length];

            for (var coordinateY = 0U; coordinateY < mip.Height; coordinateY++)
            {
                var row = plan.Offsets[index] + (ulong)coordinateY * plan.Pitches[index];

                if (plane.Mode == 0)
                {
                    var from = plane.Offset + sliceOffset + mip.Offset + (ulong)coordinateY * mip.Pitch * plane.Bytes;
                    var count = mip.Width * plane.Bytes;

                    if (from > (ulong)source.Length || count > (ulong)source.Length - from)
                    {
                        return false;
                    }

                    source
                        .Slice(
                            start: (int)from,
                            length: (int)count)
                        .CopyTo(
                            destination: destination.Slice(
                                start: (int)row,
                                length: (int)count));

                    continue;
                }

                var tiledY = coordinateY + mip.TailY;

                var rowBase = plane.Offset
                    + sliceOffset
                    + mip.Offset
                    + (ulong)(tiledY / plane.TileHeight) * (mip.Pitch / plane.TileWidth) * plane.Alignment;

                var rowPattern = patterns[1][tiledY % plane.TileHeight] | patterns[2][0];

                var targetRow = destination.Slice(
                    start: (int)row,
                    length: (int)activeRowBytes);

                var copied = plane.Bytes switch
                {
                    1 => CopyTiledTextureRow<byte>(
                        source: source,
                        destination: targetRow,
                        columnOffsets: xOffsets,
                        rowBase: rowBase,
                        rowPattern: rowPattern),
                    2 => CopyTiledTextureRow<ushort>(
                        source: source,
                        destination: targetRow,
                        columnOffsets: xOffsets,
                        rowBase: rowBase,
                        rowPattern: rowPattern),
                    4 => CopyTiledTextureRow<uint>(
                        source: source,
                        destination: targetRow,
                        columnOffsets: xOffsets,
                        rowBase: rowBase,
                        rowPattern: rowPattern),
                    8 => CopyTiledTextureRow<ulong>(
                        source: source,
                        destination: targetRow,
                        columnOffsets: xOffsets,
                        rowBase: rowBase,
                        rowPattern: rowPattern),
                    16 => CopyTiledTextureRow<UInt128>(
                        source: source,
                        destination: targetRow,
                        columnOffsets: xOffsets,
                        rowBase: rowBase,
                        rowPattern: rowPattern),
                    var _ => false
                };

                if (!copied)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool CopyTiledTextureRow<T>(
        ReadOnlySpan<byte> source,
        Span<byte> destination,
        ReadOnlySpan<ulong> columnOffsets,
        ulong rowBase,
        uint rowPattern) where T : unmanaged
    {
        var blocks = MemoryMarshal.Cast<byte, T>(span: destination);
        var lastSourceOffset = source.Length - Unsafe.SizeOf<T>();

        if (lastSourceOffset < 0 || columnOffsets.Length != blocks.Length)
        {
            return false;
        }

        ref var sourceStart = ref MemoryMarshal.GetReference(span: source);

        for (var column = 0; column < blocks.Length; column++)
        {
            var sourceOffset = rowBase + (columnOffsets[index: column] | rowPattern);

            if (sourceOffset > (ulong)lastSourceOffset)
            {
                return false;
            }

            blocks[index: column] = Unsafe.ReadUnaligned<T>(
                source: ref Unsafe.Add(
                    source: ref sourceStart,
                    elementOffset: (int)sourceOffset));
        }

        return true;
    }

    private static bool TextureUploadFormat(
        uint format)
    {
        return HostTextureViewFormats.IsSampledColorFormat(format: format);
    }

    private static bool UploadTextureTexture(
        nint queue,
        nint guest,
        nint host,
        out string failure,
        OrderedTextureUploads? ordered = null,
        bool allowUnorderedAccess = false,
        TextureUploadSelection? selection = null,
        ImmutableArray<(ulong SectionId, ulong ByteOffset, ulong ByteLength)> expectedBacking = default,
        bool requireBackingIdentity = false)
    {
        using var stageTiming = BeginTiming(stage: GraphicsStage.UploadTexture);

        var resource = (ResourceObject*)guest;
        var description = resource->Description;

        var gpuWriteFlags = allowUnorderedAccess
            ? TextureAttachmentFlags
            : TextureGpuWriteFlags;

        if ((description.Flags & gpuWriteFlags) != 0
            || resource->Address == 0
            || !HostTextureViewFormats.TryGetColorCopyFormat(
                storage: description.Format,
                format: out var copyFormat)
            || !TryPlanTextureTexture(
                description: description,
                plan: out var plan)
            || plan == null)
        {
            failure = "CPU texture description or format refused";

            Console.Error.WriteLine(
                value:
                $"[graphics] R16 CPU texture refused: flags=0x{description.Flags:X}, layout=0x{description.Layout:X}, format={description.Format}, mips={description.MipLevels}.");

            return false;
        }

        if (selection is { } selected)
        {
            if (!selected.Valid(plan: plan) || allowUnorderedAccess)
            {
                failure = "CPU texture view selection refused";

                return false;
            }

            if (selected.IsWhole(plan: plan))
            {
                selection = null;
            }
        }

        var versioned = selection is null
            && VersionedTextureUploadsEnabled
            && plan.Bytes <= MaximumBucketedTextureUploadBytes;

        var allowRetiredPrivate = !requireBackingIdentity && !BlockCopyPolicy.IsCompressed(format: description.Format);

        var utility = AcquireTextureUploadContext(
            requestedBytes: plan.Bytes,
            versioned: versioned);

        var transferred = false;

        try
        {
            if (!PrepareGuestTextureUpload(
                    utility: utility,
                    plan: plan,
                    resource: resource,
                    allowUnorderedAccess: allowUnorderedAccess,
                    direct: out var direct,
                    failure: out failure,
                    selection: selection,
                    expectedBacking: expectedBacking,
                    allowRetiredPrivate: allowRetiredPrivate))
            {
                Console.Error.WriteLine(
                    value: $"[graphics] Texture upload refused: {failure}; "
                    + $"generation={resource->Generation}; address=0x{resource->Address:X}; "
                    + $"format={description.Format}; layout=0x{description.Layout:X}; view={selection}.");

                return false;
            }

            var staging = utility.Upload;
            var list = utility.List;

            TransitionHostResource(
                list: list,
                resource: host,
                before: 0,
                after: CopyDestination);

            for (var index = 0; index < plan.Pitches.Length; index++)
            {
                if (selection is { } range
                    && !range.Contains(
                        index: index,
                        levels: description.MipLevels))
                {
                    continue;
                }

                var mip = index % description.MipLevels;

                var footprint = new HostTextureTransferFootprint(
                    Subresource: (uint)index,
                    Format: copyFormat,
                    Width: (uint)Math.Max(
                        val1: 1UL,
                        val2: description.Width >> mip),
                    Height: Math.Max(
                        val1: 1U,
                        val2: description.Height >> mip),
                    RowPitch: plan.Pitches[index],
                    Offset: plan.Offsets[index]);

                RecordHostTextureTransfer(
                    list: list,
                    texture: host,
                    buffer: staging,
                    bufferBytes: plan.Bytes,
                    footprint: footprint,
                    upload: true);
            }

            TransitionHostResource(
                list: list,
                resource: host,
                before: CopyDestination,
                after: 0);

            if (ordered is null)
            {
                utility.SubmitAndWait(queue: queue);
            }
            else
            {
                ordered.Submit(
                    context: utility,
                    destination: host);

                transferred = true;
            }

            ReportUtilityExecution();

            TraceGraphicsSuccess(
                message:
                $"[graphics] IRX-GFX-TEXTURE-R16: {(transferred ? "QUEUED" : "UPLOADED")} {description.Width}x{description.Height}, mips={description.MipLevels}, bytes={plan.Bytes} from console layout; directLinear={direct}.");

            return true;
        }
        finally
        {
            if (!transferred)
            {
                utility.Dispose();
            }
        }
    }

    internal static void CreateUtilityCommandList(
        out nint allocator,
        out nint list)
    {
        allocator = 0;

        list = 0;

        nint created = 0;

        var device = (nint)_host;
        var iid = AllocatorId;

        CheckHostResult(
            resultCode: ((delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)Slot(
                value: device,
                index: 9))(
                device,
                0,
                &iid,
                &created),
            operation: "R16 utility allocator");

        allocator = created;

        if (allocator == 0)
        {
            throw new InvalidOperationException(message: "R16 utility allocator returned null.");
        }

        var listId = HostListId;

        created = 0;

        CheckHostResult(
            resultCode: ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint, nint, Guid*, nint*, int>)Slot(
                value: device,
                index: 12))(
                device,
                0,
                0,
                allocator,
                0,
                &listId,
                &created),
            operation: "R16 utility list");

        list = created;

        if (list == 0)
        {
            throw new InvalidOperationException(message: "R16 utility list returned null.");
        }
    }

    private static void SubmitUtilityCommandList(
        nint queue,
        nint list)
    {
        using var stageTiming = BeginTiming(stage: GraphicsStage.UtilitySubmit);

        CheckHostResult(
            resultCode: ((delegate* unmanaged[Stdcall]<nint, int>)Slot(
                value: list,
                index: 9))(list),
            operation: "R16 utility close");

        ((delegate* unmanaged[Stdcall]<nint, uint, nint*, void>)Slot(
            value: queue,
            index: 10))(
            queue,
            1,
            &list);

        WaitForHostCompletion(queue: queue);
    }

    internal static void ReleaseUtilityCommands(
        nint list,
        nint allocator,
        nint resource)
    {
        if (list != 0)
        {
            _ = HostRelease(value: list);
        }

        if (allocator != 0)
        {
            _ = HostRelease(value: allocator);
        }

        if (resource != 0)
        {
            _ = HostRelease(value: resource);
        }
    }

    private static void VerifyTextureTexturePlan()
    {
        VerifyViewScopedTextureUpload();
        VerifyColorStats();

        var description = new ResourceDescription
        {
            Dimension = 3,
            Width = 65,
            Height = 3,
            DepthOrArraySize = 1,
            MipLevels = 1,
            SampleCount = 1,
            Format = 28,
            Layout = 1
        };

        if (!TryPlanTextureTexture(
                description: description,
                plan: out var plan)
            || plan == null
            || plan.Pitches[0] != 512
            || plan.Offsets[0] != 0
            || plan.Bytes != 1536)
        {
            throw new InvalidOperationException(message: "R16 linear staging footprint regression failed.");
        }

        var source = new byte[(int)plan.Layout.Size];
        var destination = new byte[(int)plan.Bytes];
        var plane = plan.Layout.Planes[0];
        var mip = plane.Mips[0];

        for (var coordinateY = 0U; coordinateY < 3; coordinateY++)
        {
            for (var coordinateX = 0U; coordinateX < 65; coordinateX++)
            {
                var offset = (int)(plane.Offset
                    + mip.Offset
                    + ((ulong)coordinateY * mip.Pitch + coordinateX) * plane.Bytes);

                BinaryPrimitives.WriteUInt32LittleEndian(
                    destination: source.AsSpan(start: offset),
                    value: coordinateX | (coordinateY << 16) | 0xFF000000U);
            }
        }

        if (!DetileTextureTexture(
                plan: plan,
                source: source,
                destination: destination)
            || ReadDescriptorUInt32(
                bytes: destination,
                offset: 2 * 512 + 64 * 4)
            != 0xFF020040U
            || DetileTextureTexture(
                plan: plan,
                source: source.AsSpan(
                    start: 0,
                    length: source.Length - 1),
                destination: destination))
        {
            throw new InvalidOperationException(message: "R16 texture staging copy regression failed.");
        }

        description.DepthOrArraySize = 2;

        if (!TryPlanTextureTexture(
                description: description,
                plan: out var cachedLayout)
            || cachedLayout == null
            || !TryPlanTextureTexture(
                description: description,
                plan: out var reusedLayout)
            || !ReferenceEquals(
                objA: cachedLayout,
                objB: reusedLayout))
        {
            throw new InvalidOperationException(message: "R77 immutable texture plan reuse failed.");
        }

        var changedLayout = description;
        changedLayout.Width += 1;

        if (!TryPlanTextureTexture(
                description: changedLayout,
                plan: out var isolatedLayout)
            || ReferenceEquals(
                objA: cachedLayout,
                objB: isolatedLayout))
        {
            throw new InvalidOperationException(message: "R77 texture plan cache did not isolate differing extents.");
        }

        if (!TryPlanTextureTexture(
                description: description,
                plan: out var arrayPlan)
            || arrayPlan == null
            || arrayPlan.Pitches.Length != 2)
        {
            throw new InvalidOperationException(message: "Indexed UI array staging footprint failed.");
        }

        var arraySource = new byte[(int)arrayPlan.Layout.Size];
        var arrayDestination = new byte[(int)arrayPlan.Bytes];
        var arrayPlane = arrayPlan.Layout.Planes[0];

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: arraySource.AsSpan(start: (int)arrayPlane.Offset),
            value: 0x10203040U);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: arraySource.AsSpan(start: (int)(arrayPlane.Offset + arrayPlane.SliceSize)),
            value: 0x50607080U);

        if (!DetileTextureTexture(
                plan: arrayPlan,
                source: arraySource,
                destination: arrayDestination)
            || ReadDescriptorUInt32(
                bytes: arrayDestination,
                offset: (int)arrayPlan.Offsets[0])
            != 0x10203040U
            || ReadDescriptorUInt32(
                bytes: arrayDestination,
                offset: (int)arrayPlan.Offsets[1])
            != 0x50607080U)
        {
            throw new InvalidOperationException(message: "Indexed UI array slice isolation failed.");
        }

        Console.WriteLine(value: "[graphics-probe] Indexed UI texture-array slice staging passed (CPU only).");
        Console.WriteLine(value: "[graphics-probe] R77 immutable texture plan reuse and isolation passed (CPU only).");

        description.Width = 64;
        description.DepthOrArraySize = 1;

        if (!TryPlanTextureTexture(
                description: description,
                plan: out var tight)
            || tight == null)
        {
            throw new InvalidOperationException(message: "R76 tight linear texture plan failed.");
        }

        var tightSource = new byte[(int)tight.Layout.Size];
        var tightTarget = new byte[(int)tight.Bytes];
        var tightPlane = tight.Layout.Planes[0];
        var tightMip = tightPlane.Mips[0];
        var tightOffset = (int)(tightPlane.Offset + tightMip.Offset);

        for (var i = 0; i < tightTarget.Length; i++)
        {
            tightSource[tightOffset + i] = (byte)(i * 17);
        }

        if (!DetileTextureTexture(
                plan: tight,
                source: tightSource,
                destination: tightTarget)
            || !tightSource
                .AsSpan(
                    start: tightOffset,
                    length: tightTarget.Length)
                .SequenceEqual(other: tightTarget))
        {
            throw new InvalidOperationException(message: "R76 tight linear staging mismatch.");
        }

        description.Width = 133;
        description.Height = 79;
        description.MipLevels = 4;
        description.DepthOrArraySize = 2;

        foreach (var layout in new uint[] { 0x101, 0x105, 0x10A })
        {
            description.Layout = layout;

            foreach (var format in new uint[] { 61, 56, 28, 71, 77 })
            {
                description.Format = format;
                VerifyTiledTextureStaging(description: description);
            }
        }

        Console.WriteLine(
            value:
            "[graphics-probe] Linear and tiled staging parity passed for 1-, 2-, 4-, 8- and 16-byte blocks (CPU only).");

        description.DepthOrArraySize = 1;
        description.Format = 28;
        description.Layout = 0x11B;

        if (TryPlanTextureTexture(
                description: description,
                plan: out var _))
        {
            throw new InvalidOperationException(message: "R16 unsupported XOR texture layout was accepted.");
        }

        Console.WriteLine(
            value:
            "[graphics-probe] R16 linear texture staging, bounds and unsupported-layout checks passed (CPU only).");
    }

    private static void VerifyTiledTextureStaging(
        ResourceDescription description)
    {
        if (!TryPlanTextureTexture(
                description: description,
                plan: out var plan)
            || plan == null)
        {
            throw new InvalidOperationException(
                message: $"Tiled staging plan refused format {description.Format}, layout 0x{description.Layout:X}.");
        }

        var source = new byte[(int)plan.Layout.Size];
        var destination = new byte[(int)plan.Bytes];

        if (description.Layout == 0x105 && description.Format == 71)
        {
            VerifyTextureGeometryReuse(
                plan: plan,
                selection: new TextureUploadSelection(
                    FirstMip: 1,
                    Mips: 2,
                    FirstSlice: 1,
                    Slices: 1),
                address: 0x200003,
                source: source,
                pageSize: 4096);
        }

        new Random(Seed: 76).NextBytes(buffer: source);
        var plane = plan.Layout.Planes[0];
        var patterns = plane.Patterns();

        if (!DetileTextureTexture(
                plan: plan,
                source: source,
                destination: destination))
        {
            throw new InvalidOperationException(message: "Tiled staging failed for an authored plan.");
        }

        for (var subresource = 0; subresource < plan.Pitches.Length; subresource++)
        {
            var mip = plane.Mips[subresource % plane.Mips.Length];
            var slice = (ulong)(subresource / plane.Mips.Length) * plane.SliceSize;

            for (var coordinateY = 0U; coordinateY < mip.Height; coordinateY++)
            {
                for (var coordinateX = 0U; coordinateX < mip.Width; coordinateX++)
                {
                    var tiledX = coordinateX + mip.TailX;
                    var tiledY = coordinateY + mip.TailY;

                    var tile = (ulong)(tiledY / plane.TileHeight) * (mip.Pitch / plane.TileWidth)
                        + tiledX / plane.TileWidth;

                    var withinTile = patterns[0][tiledX % plane.TileWidth]
                        | patterns[1][tiledY % plane.TileHeight]
                        | patterns[2][0];

                    var from = plane.Offset + slice + mip.Offset + tile * plane.Alignment + withinTile;

                    var to = plan.Offsets[subresource]
                        + (ulong)coordinateY * plan.Pitches[subresource]
                        + (ulong)coordinateX * plane.Bytes;

                    if (!source
                            .AsSpan(
                                start: (int)from,
                                length: (int)plane.Bytes)
                            .SequenceEqual(
                                other: destination.AsSpan(
                                    start: (int)to,
                                    length: (int)plane.Bytes)))
                    {
                        throw new InvalidOperationException(
                            message: $"Tiled staging differs from scalar addressing for format {description.Format}.");
                    }
                }
            }
        }
    }

    private readonly record struct TexturePlanKey(
        uint Dimension,
        ulong Alignment,
        ulong Width,
        uint Height,
        ushort Slices,
        ushort Mips,
        uint Format,
        uint Samples,
        uint Quality,
        uint Layout,
        uint Flags);
}
