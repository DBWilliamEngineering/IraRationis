// /*
//  * @file RectangleGuestDraw.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\RectangleGuestDraw.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Diagnostics.Models;
using IraRationis.Graphics.Drawing;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Raster;
using IraRationis.Shaders.VertexFetch.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int RectangleConstantArrayBytes = 256 * 64;

    internal const int RectangleConstantBytes = 48;

    private const int RectangleVertexOffset = 256;

    private const int RectangleStackSnapshotLimit = 1024;

    private const int MaximumNonIndexedRectangleUpload = 4 * 1024 * 1024;

    private static int _rectangleInputReports;

    private static int _indexedLayoutReports;

    private static int _indexedConstantReports;

    private static readonly bool EnableNarrowVertexReads =
        Environment.GetEnvironmentVariable(variable: "IRX_NARROW_VERTEX_READS") != "0";

    private static int _vertexReads;

    private static readonly bool EnableSparseUpload =
        Environment.GetEnvironmentVariable(variable: "IRX_SPARSE_INDEX_UPLOAD") == "1";

    private static int _sparseUploads;

    private static readonly ConditionalWeakTable<RecordedCommandState,
            Dictionary<(nint Pipeline, nint Root, uint Stride, bool IndexedColor, bool DepthBound, uint ColorFormat),
                RectanglePipeline>>
        RectanglePipelines = new();

    private static bool TryReadVertexInputLayout(
        ulong address,
        uint count,
        out VertexInputElement[]? elements)
    {
        elements = null;

        if (count == 0)
        {
            elements = [];

            return true;
        }

        if (count > 32
            || address == 0
            || 32UL * count > ulong.MaxValue - address
            || sizeof(NativeVertexInputElement) != 32)
        {
            return false;
        }

        var result = new VertexInputElement[(int)count];

        Span<byte> record = stackalloc byte[32];
        Span<byte> name = stackalloc byte[64];

        for (var index = 0; index < result.Length; index++)
        {
            if (!TryReadGuestMemory(
                    address: address + (ulong)index * 32,
                    destination: record))
            {
                return false;
            }

            var pointer = BinaryPrimitives.ReadUInt64LittleEndian(source: record);
            var length = 0;

            if (pointer == 0 || pointer > ulong.MaxValue - (ulong)name.Length)
            {
                return false;
            }

            for (; length < name.Length; length++)
            {
                if (!TryReadGuestMemory(
                        address: pointer + (ulong)length,
                        destination: name.Slice(
                            start: length,
                            length: 1)))
                {
                    return false;
                }

                if (name[index: length] == 0)
                {
                    break;
                }

                if (name[index: length] is < 32 or > 126)
                {
                    return false;
                }
            }

            if (length == 0 || length == name.Length)
            {
                return false;
            }

            result[index] = new VertexInputElement(
                Name: Encoding.ASCII.GetString(bytes: name[..length]),
                Index: BinaryPrimitives.ReadUInt32LittleEndian(source: record[8..]),
                Format: BinaryPrimitives.ReadUInt32LittleEndian(source: record[12..]),
                Slot: BinaryPrimitives.ReadUInt32LittleEndian(source: record[16..]),
                Offset: BinaryPrimitives.ReadUInt32LittleEndian(source: record[20..]),
                Class: BinaryPrimitives.ReadUInt32LittleEndian(source: record[24..]),
                Step: BinaryPrimitives.ReadUInt32LittleEndian(source: record[28..]));
        }

        elements = result;

        return true;
    }

    private static uint RectangleElementBytes(
        VertexInputElement element)
    {
        return (element.Name.ToUpperInvariant(), element.Format) switch
        {
            ("POSITION", 6) => 12,
            ("POSITION", 2) => 16,
            ("COLOR", 2) => 16,
            ("COLOR", 10 or 11) => 8,
            ("COLOR", 24 or 28 or 87) => 4,
            ("TEXCOORD", 16) => 8,
            ("TEXCOORD", 34 or 35) => 4,
            var _ => 0
        };
    }

    private static bool TryNormalizeRectangleLayout(
        VertexInputElement[]? input,
        uint stride,
        out VertexInputElement[] elements)
    {
        elements = [];

        if (input is not { Length: 3 } || stride is 0 or > 256)
        {
            return false;
        }

        var result = new VertexInputElement[input.Length];
        var seen = 0U;
        var next = 0U;

        for (var index = 0; index < input.Length; index++)
        {
            var element = input[index];

            var semantic = element.Name.ToUpperInvariant() switch
            {
                "POSITION" => 1U,
                "COLOR" => 2U,
                "TEXCOORD" => 4U,
                var _ => 0U
            };

            var width = RectangleElementBytes(element: element);

            var offset = element.Offset == uint.MaxValue
                ? next
                : element.Offset;

            if (semantic == 0
                || (seen & semantic) != 0
                || element.Index != 0
                || element.Slot != 0
                || element.Class != 0
                || element.Step != 0
                || width == 0
                || offset > stride
                || width > stride - offset)
            {
                return false;
            }

            seen |= semantic;

            next = offset + width;

            result[index] = element with
            {
                Offset = offset
            };
        }

        elements = result;

        return seen == 7;
    }

    private static bool TryNormalizeIndexedRectangleLayout(
        VertexInputElement[]? input,
        uint stride,
        out VertexInputElement[] elements)
    {
        elements = [];

        if (stride != 16 || input is not { Length: 3 })
        {
            return false;
        }

        VertexInputElement[] expected =
        [
            new(
                Name: "COLOR",
                Index: 0,
                Format: 28,
                Slot: 0,
                Offset: 0,
                Class: 0,
                Step: 0),
            new(
                Name: "COLOR",
                Index: 1,
                Format: 28,
                Slot: 0,
                Offset: 4,
                Class: 0,
                Step: 0),
            new(
                Name: "POSITION",
                Index: 0,
                Format: 16,
                Slot: 0,
                Offset: 8,
                Class: 0,
                Step: 0)
        ];

        for (var index = 0; index < expected.Length; index++)
        {
            var element = input[index] with
            {
                Name = input[index]
                    .Name.ToUpperInvariant()
            };

            if (element != expected[index])
            {
                return false;
            }
        }

        elements = expected;

        return true;
    }

    private static bool RejectRectangleDraw(
        string reason)
    {
        if (ShouldReportGraphicsRefusal(
                counter: ref _rectangleContractRefusals,
                count: out var count))
        {
            Console.Error.WriteLine(value: $"[graphics] IRX-GFX-DRAW-R14: REFUSED: {reason}; observations={count}.");
        }

        return false;
    }

    private static bool SupportsRectangleTargets(
        uint colorFormat,
        bool indexedColor,
        bool depthBound)
    {
        return colorFormat switch
        {
            HostTextureViewFormats.A8Unorm => indexedColor && !depthBound,
            HostTextureViewFormats.Rgba8Unorm => !indexedColor || depthBound,
            var _ => false
        };
    }

    private static bool TryPrepareRectangleHostState(
        GraphicsPipelineMetadata guest,
        uint colorFormat,
        bool indexedColor,
        bool depthBound,
        out GraphicsPipelineMetadata host)
    {
        host = guest;

        if (!SupportsRectangleTargets(
                colorFormat: colorFormat,
                indexedColor: indexedColor,
                depthBound: depthBound)
            || !DepthTargetPolicy.TryGetHostState(
                guest: guest,
                depthBound: depthBound,
                host: out host)
            || (colorFormat == HostTextureViewFormats.A8Unorm
                && !ReferenceEquals(
                    objA: guest,
                    objB: host)))
        {
            return false;
        }

        var targets = host.State.SingleOrDefault(predicate: static record => record.Kind == 15);

        return targets is { Bytes.Length: 40 }
            && BinaryPrimitives.ReadUInt32LittleEndian(source: targets.Bytes) == 15
            && IsPipelineStateCompatible(
                record: targets,
                rectangle: !indexedColor,
                allowDepthless: !depthBound,
                colorFormat: colorFormat);
    }

    private static RectanglePipeline? GetRectanglePipeline(
        RecordedCommandState state,
        uint stride,
        bool indexedColor,
        bool depthBound,
        uint colorFormat)
    {
        var rootSignature = state.Graphics.Signature;

        if (!IsRootSignature(value: rootSignature))
        {
            _ = RejectRectangleDraw(reason: "missing or invalid bound root signature");

            return null;
        }

        var cache = RectanglePipelines.GetOrCreateValue(key: state);

        var key = (state.Pipeline, Root: rootSignature, Stride: stride, IndexedColor: indexedColor,
            DepthBound: depthBound,
            ColorFormat: colorFormat);

        if (cache.TryGetValue(
                key: key,
                value: out var cached))
        {
            return cached;
        }

        GraphicsPipelineMetadata? metadata;

        lock (PipelineGate)
        {
            _ = GraphicsPipelines.TryGetValue(
                key: state.Pipeline,
                value: out metadata);
        }

        VertexInputElement[] elements;

        if (metadata == null
            || metadata.Root != rootSignature
            || !metadata.IsStream
            || !metadata.CompleteStream
            || metadata.Shaders.Count != 2
            || !(indexedColor
                ? TryNormalizeIndexedRectangleLayout(
                    input: metadata.InputLayout,
                    stride: stride,
                    elements: out elements)
                : TryNormalizeRectangleLayout(
                    input: metadata.InputLayout,
                    stride: stride,
                    elements: out elements)))
        {
            _ = RejectRectangleDraw(reason: "pipeline incomplete or unsupported input elements (see draw report)");

            return null;
        }

        if (!TryPrepareRectangleHostState(
                guest: metadata,
                colorFormat: colorFormat,
                indexedColor: indexedColor,
                depthBound: depthBound,
                host: out var hostMetadata))
        {
            _ = RejectRectangleDraw(reason: "pipeline output state is unsupported for the bound targets");

            return null;
        }

        var vertex = metadata.Shaders.SingleOrDefault(predicate: static stage => stage.Stage == 1);
        var pixel = metadata.Shaders.SingleOrDefault(predicate: static stage => stage.Stage == 2);

        if (vertex == null || pixel == null)
        {
            _ = RejectRectangleDraw(reason: "shader stages unsupported");

            return null;
        }

        if (SharedRectanglePipelines.Acquire(
                metadata: metadata,
                state: state) is { } shared)
        {
            cache.Add(
                key: key,
                value: shared);

            return shared;
        }

        void* root = null;

        nint pipeline = 0;

        try
        {
            var report = Console.Error;

            var rootBytes = RootSignatureBlob(value: metadata.Root)
                .ToArray();

            var pair = indexedColor
                ? Rdna2RectangleCompiler.TranslateIndexedColor(
                    vertex: vertex.Container.Bytes,
                    pixel: pixel.Container.Bytes,
                    root: rootBytes)
                : Rdna2RectangleCompiler.Translate(
                    vertex: vertex.Container.Bytes,
                    pixel: pixel.Container.Bytes,
                    root: rootBytes);

            var dualMask = pair.SamplesDualMasks;

            if (dualMask && !IsPositionColorUvLayout(elements: elements))
            {
                _ = RejectRectangleDraw(
                    reason: "dual-mask shader requires POSITION float3, COLOR RGBA8 and TEXCOORD float2");

                return null;
            }

            report.WriteLine(
                value: dualMask
                    ? "[graphics] Recognized rectangle with two sampled alpha masks."
                    : indexedColor
                        ? pair.IndexedArray
                            ? "[graphics] IRX-GFX-SHADER-R23: recognized indexed array color transform; up to 256 parameter blocks."
                            : $"[graphics] IRX-GFX-SHADER-R22: recognized indexed triangle color transform; {pair.IndexedVertexConstantBytes}-byte vertex CBV."
                        : "[graphics] IRX-GFX-SHADER-R14: recognized rectangle IA fetch / perspective COLOR / CBV modulation; b27, space1.");

            var vertexShader = CompileHostShader(
                source: pair.VertexSource,
                profile: "vs_5_1",
                report: report);

            var geometryShader = indexedColor
                ? null
                : CompileHostShader(
                    source: pair.GeometrySource,
                    profile: "gs_5_1",
                    report: report);

            var pixelShader = CompileHostShader(
                source: pair.PixelSource,
                profile: "ps_5_1",
                report: report);

            // The descriptor table is lowered to a root CBV. It is populated only after the preceding guest work.
            var contract = new VertexFetchShaderPair(
                VertexSource: string.Empty,
                PixelSource: string.Empty,
                Register: pair.Register,
                Space: pair.Space,
                Position: default(VertexFetchField),
                Attribute: default(VertexFetchField));

            var blob = SerializeHostRoot(
                pair: contract,
                report: report,
                rectangle: true,
                dualMask: dualMask);

            if (vertexShader == null
                || (!indexedColor && geometryShader == null)
                || pixelShader == null
                || blob == null)
            {
                _ = RejectRectangleDraw(reason: "host shader compilation or root serialization failed");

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
                    _ = RejectRectangleDraw(reason: $"host root creation HRESULT=0x{resultCode:X8}");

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

                            report.WriteLine(
                                value:
                                $"[graphics] R14 input {element.Name}: format={element.Format}, offset={element.Offset}.");
                        }

                        pipeline = CreatePipelineCandidate(
                            root: root,
                            vertexShader: vertexShader,
                            pixelShader: pixelShader,
                            pipeline: hostMetadata,
                            report: report,
                            geometryShader: geometryShader,
                            inputElements: native,
                            inputCount: (uint)elements.Length,
                            allowDepthless: !depthBound,
                            colorFormat: colorFormat);
                    }
                }
            }

            if (pipeline == 0)
            {
                _ = RejectRectangleDraw(reason: "host rectangle PSO creation failed");

                return null;
            }

            var result = new RectanglePipeline(
                Root: (nint)root,
                Pipeline: pipeline,
                Elements: elements,
                IndexedArray: pair.IndexedArray,
                DualMask: dualMask,
                IndexedVertexConstantBytes: pair.IndexedVertexConstantBytes,
                WritesDepth: depthBound && DepthTargetPolicy.WritesDepth(pipeline: hostMetadata));

            state.HostViews.Add(item: (nint)root);

            root = null;

            state.HostViews.Add(item: pipeline);

            pipeline = 0;

            cache.Add(
                key: key,
                value: result);

            SharedRectanglePipelines.Publish(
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
            _ = RejectRectangleDraw(reason: exception.Message);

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

    private static bool TryGetRectangleVertexRange(
        RecordedBufferView vertex,
        uint first,
        uint count,
        out (ulong Address, int Bytes) range)
    {
        range = default((ulong Address, int Bytes));

        var stride = vertex.FormatOrStride;
        var start = (ulong)first * stride;
        var bytes = (ulong)count * stride;
        var addressLimit = (ulong)nint.MaxValue;

        if (stride is 0 or > 256
            || count == 0
            || count % 3 != 0
            || vertex.Address == 0
            || start > vertex.Size
            || bytes > vertex.Size - start
            || bytes > MaximumNonIndexedRectangleUpload - RectangleVertexOffset
            || vertex.Address > addressLimit
            || start > addressLimit - vertex.Address
            || bytes > addressLimit - vertex.Address - start)
        {
            return false;
        }

        range = (vertex.Address + start, (int)bytes);

        return true;
    }

    private static bool TryRecordRectangleGuestDraw(
        nint self,
        uint vertices,
        uint instances,
        uint first,
        uint firstInstance,
        bool indexed = false,
        int baseVertex = 0)
    {
        using var stageTiming = BeginTiming(stage: GraphicsStage.RecordRectangle);

        if (!ExecuteGuestVertexFetch)
        {
            return RejectRectangleDraw(reason: "guest execution explicitly disabled");
        }

        var state = StateFor(self: self);
        var indexedColor = indexed && state.Topology == 4;
        var depthHandle = state.Depth;

        if (_host == null
            || Host(value: self) == 0
            || *(uint*)(self + 0x10) != 0
            || instances != 1
            || firstInstance != 0
            || (!indexedColor && state.Topology != RectangleRectangleTopology)
            || state.Viewports is not { Length: 1 }
            || state.Scissors is not { Length: 1 }
            || state.Targets.Length != 1
            || (indexed && !indexedColor && !depthHandle.HasValue)
            || state.Vertices.Count != 1
            || !state.Vertices.TryGetValue(
                key: 0,
                value: out var vertex)
            || state.Graphics.Tables.Count != 1
            || !state.Graphics.Tables.TryGetValue(
                key: 0,
                value: out var table)
            || state.Graphics.Views.Count != 0
            || (indexedColor
                ? state.Graphics.Constants.Count != 1 || !state.Graphics.Constants.ContainsKey(key: 1)
                : state.Graphics.Constants.Count != 0))
        {
            return RejectRectangleDraw(reason: "unsupported rectangle draw or binding shape");
        }

        var stride = vertex.FormatOrStride;

        IndexedUploadPlan? plan = null;
        var vertexRange = (vertex.Address, Bytes: 0);

        if (indexed)
        {
            if (vertices == 0
                || vertices % 3 != 0
                || state.Index is not { } index
                || !TryPlanIndexedUpload(
                    vertex: vertex,
                    index: index,
                    count: vertices,
                    first: first,
                    baseVertex: baseVertex,
                    plan: out plan))
            {
                return RejectRectangleDraw(reason: "invalid or unsupported indexed input assembly extent");
            }
        }
        else if (!TryGetRectangleVertexRange(
                     vertex: vertex,
                     first: first,
                     count: vertices,
                     range: out vertexRange))
        {
            return RejectRectangleDraw(reason: "invalid non-indexed rectangle vertex range");
        }

        var capacity = plan?.Capacity ?? RectangleVertexOffset + vertexRange.Bytes;

        if (stride is 0 or > 256
            || vertex.Size < stride * 3U
            || vertex.Address == 0
            || table == 0
            || state.MemoryBoundaries.Count > MaximumMemoryOperations - 2
            || state.HostViews.Count > MaximumCommandHostViews - 5)
        {
            return RejectRectangleDraw(reason: "vertex extent, descriptor or command-list budget invalid");
        }

        if (!TryResolveClear(
                self: self,
                handle: state.Targets[0],
                kind: 20,
                host: out var color,
                cpuHandle: out var rtv,
                viewFormat: out var colorFormat,
                guestResource: out var target)
            || !SupportsRectangleTargets(
                colorFormat: colorFormat,
                indexedColor: indexedColor,
                depthBound: depthHandle.HasValue))
        {
            return RejectRectangleDraw(reason: "unsupported color target view");
        }

        var translated = GetRectanglePipeline(
            state: state,
            stride: stride,
            indexedColor: indexedColor,
            depthBound: depthHandle.HasValue,
            colorFormat: colorFormat);

        if (translated == null)
        {
            return false;
        }

        if (translated.DualMask && indexed)
        {
            return RejectRectangleDraw(reason: "sampled mask rectangle requires non-indexed input");
        }

        var constantOffset = 0;

        if (translated.IndexedArray)
        {
            if (plan == null || !indexedColor)
            {
                return RejectRectangleDraw(reason: "indexed array pipeline requires indexed triangle input");
            }

            constantOffset = checked((capacity + 255) & ~255);

            capacity = checked(constantOffset + RectangleConstantArrayBytes);

            if (capacity > MaximumIndexedUpload)
            {
                return RejectRectangleDraw(reason: "indexed array upload exceeds budget");
            }
        }

        nint depth = 0;
        nint depthTarget = 0;
        nuint dsv = 0;

        if (depthHandle is { } boundDepth
            && (!TryResolveClear(
                    self: self,
                    handle: boundDepth,
                    kind: 21,
                    host: out depth,
                    cpuHandle: out dsv,
                    viewFormat: out var depthFormat,
                    guestResource: out depthTarget)
                || depthFormat != 20
                || color == depth))
        {
            return RejectRectangleDraw(reason: "unsupported depth target view");
        }

        DualMaskRectangleBindings? bindings = null;

        if (translated.DualMask
            && !TryBindDualMaskTextures(
                state: state,
                table: table,
                target: color,
                bindings: out bindings))
        {
            return false;
        }

        if (!TryReserveRectangleUpload(
                state: state,
                bytes: capacity,
                slice: out var upload))
        {
            return RejectRectangleDraw(reason: "could not reserve recorded rectangle upload storage");
        }

        var gpu = upload.GpuAddress;

        var constants = table
            + (translated.DualMask
                ? DualMaskConstantsOffset
                : 0UL);

        var deferred = new RectangleUpload(
            table: constants,
            vertex: vertexRange.Address,
            stride: stride,
            slice: upload)
        {
            Target = target,
            DepthTarget = translated.WritesDepth
                ? depthTarget
                : 0,
            AlphaOnlyTarget = colorFormat == HostTextureViewFormats.A8Unorm,
            Indexed = plan,
            IndexedColor = indexedColor,
            IndexedArray = translated.IndexedArray,
            DualMask = bindings,
            ConstantOffset = constantOffset,
            NonIndexedVertexBytes = vertexRange.Bytes,
            Capacity = capacity,
            ConstantBytes = translated.IndexedArray
                ? RectangleConstantArrayBytes
                : translated.DualMask
                    ? DualMaskConstantBytes
                    : indexedColor
                        ? translated.IndexedVertexConstantBytes
                        : RectangleConstantBytes
        };

        SealMemoryBoundary(
            self: self,
            state: state,
            write: null,
            wait: null,
            rectangle: new RectangleDrawBoundary(
                Upload: deferred,
                Complete: false));

        var list = Host(value: self);
        var commands = (ID3D12GraphicsCommandList*)list;

        var vertexBufferView = new D3D12_VERTEX_BUFFER_VIEW
        {
            BufferLocation = gpu + RectangleVertexOffset,
            SizeInBytes = (uint)(plan?.VertexBytes ?? vertexRange.Bytes),
            StrideInBytes = stride
        };

        var colorView = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = rtv };
        var depthView = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = dsv };

        TransitionHostResource(
            list: list,
            resource: color,
            before: 0,
            after: 4);

        if (depth != 0)
        {
            TransitionHostResource(
                list: list,
                resource: depth,
                before: 0,
                after: 0x10);
        }

        if (bindings is not null)
        {
            TransitionDualMaskTextures(
                list: list,
                bindings: bindings,
                before: 0,
                after: 0x80);

            var heap = (ID3D12DescriptorHeap*)bindings.Heap;

            commands->SetDescriptorHeaps(
                NumDescriptorHeaps: 1,
                ppDescriptorHeaps: &heap);
        }

        commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)translated.Pipeline);

        commands->SetGraphicsRootSignature(pRootSignature: (ID3D12RootSignature*)translated.Root);

        commands->SetGraphicsRootConstantBufferView(
            RootParameterIndex: 0,
            BufferLocation: gpu + (ulong)constantOffset);

        if (bindings is not null)
        {
            commands->SetGraphicsRootDescriptorTable(
                RootParameterIndex: 1,
                BaseDescriptor: new D3D12_GPU_DESCRIPTOR_HANDLE { ptr = bindings.GpuTable });
        }

        commands->IASetVertexBuffers(
            StartSlot: 0,
            NumViews: 1,
            pViews: &vertexBufferView);

        commands->OMSetRenderTargets(
            NumRenderTargetDescriptors: 1,
            pRenderTargetDescriptors: &colorView,
            RTsSingleHandleToDescriptorRange: false,
            pDepthStencilDescriptor: depth != 0
                ? &depthView
                : null);

        if (plan != null)
        {
            var indexBufferView = new D3D12_INDEX_BUFFER_VIEW
            {
                BufferLocation = gpu + (ulong)plan.IndexOffset,
                SizeInBytes = (uint)plan.IndexBytes,
                Format = (DXGI_FORMAT)plan.IndexFormat
            };

            commands->IASetIndexBuffer(pView: &indexBufferView);

            RecordHostGpuCommand(
                self: self,
                operation: indexedColor
                    ? "R22 triangle DrawIndexedInstanced"
                    : "R20 rectangle DrawIndexedInstanced");

            // The staged index view starts at the requested first index.
            commands->DrawIndexedInstanced(
                IndexCountPerInstance: vertices,
                InstanceCount: instances,
                StartIndexLocation: 0,
                BaseVertexLocation: baseVertex,
                StartInstanceLocation: firstInstance);
        }
        else
        {
            RecordHostGpuCommand(
                self: self,
                operation: "R14 rectangle DrawInstanced");

            commands->DrawInstanced(
                VertexCountPerInstance: vertices,
                InstanceCount: instances,
                StartVertexLocation: 0,
                StartInstanceLocation: firstInstance);
        }

        commands->OMSetRenderTargets(
            NumRenderTargetDescriptors: 0,
            pRenderTargetDescriptors: null,
            RTsSingleHandleToDescriptorRange: false,
            pDepthStencilDescriptor: null);

        if (depth != 0)
        {
            TransitionHostResource(
                list: list,
                resource: depth,
                before: 0x10,
                after: 0);
        }

        if (bindings is not null)
        {
            TransitionDualMaskTextures(
                list: list,
                bindings: bindings,
                before: 0x80,
                after: 0);
        }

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
            rectangle: new RectangleDrawBoundary(
                Upload: deferred,
                Complete: true));

        TraceGraphicsSuccess(
            message: indexedColor
                ? $"[graphics] IRX-GFX-INDEX-{(translated.IndexedArray ? "R23" : "R22")}: RECORDED indexed triangle; count={vertices}, first={first}, baseVertex={baseVertex}, awaiting submission."
                : plan == null
                    ? "[graphics] IRX-GFX-DRAW-R14: RECORDED guest rectangle; awaiting submission."
                    : $"[graphics] IRX-GFX-INDEX-R20: RECORDED indexed rectangle; count={vertices}, first={first}, baseVertex={baseVertex}, awaiting submission.");

        return true;
    }

    private static void ExecuteRectangleDrawBoundary(
        nint queue,
        RectangleDrawBoundary boundary,
        OrderedTextureUploads? ordered = null)
    {
        using var stageTiming = BeginTiming(stage: GraphicsStage.ExecuteRectangle);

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
                Environment.FailFast(message: "[graphics] R14 completion before source preparation.");
            }

            MarkGpuWrite(
                resource: upload.Target,
                queue: queue);

            if (upload.DepthTarget != 0)
            {
                MarkGpuWrite(
                    resource: upload.DepthTarget,
                    queue: queue);
            }

            Interlocked.Increment(location: ref _draws);

            if (upload.DualMask is not null)
            {
                TraceGraphicsSuccess(message: "[graphics] Dual-mask guest rectangle GPU completed.");
            }
            else if (!upload.IndexedColor)
            {
                TraceGraphicsSuccess(
                    message: "[graphics] IRX-GFX-DRAW-R14: GPU COMPLETED guest rectangle (presentation unverified).");
            }

            TraceColor(
                queue: queue,
                target: upload.Target,
                stage: upload.IndexedArray
                    ? "R23-indexed-output"
                    : upload.IndexedColor
                        ? "R22-indexed-output"
                        : upload.Indexed == null
                            ? "R14-output"
                            : "R20-indexed-output");

            if (upload.AlphaOnlyTarget)
            {
                TraceGraphicsSuccess(message: "[graphics] Depthless A8 indexed color draw GPU completed.");
            }
            else if (upload.Indexed != null)
            {
                TraceGraphicsSuccess(
                    message: upload.IndexedColor
                        ? $"[graphics] IRX-GFX-INDEX-{(upload.IndexedArray ? "R23" : "R22")}: GPU COMPLETED indexed triangle; vertexConstantBytes={upload.ConstantBytes} (content unverified)."
                        : "[graphics] IRX-GFX-INDEX-R20: GPU COMPLETED indexed rectangle (content unverified).");
            }

            return;
        }

        if (Interlocked.CompareExchange(
                location1: ref upload.Phase,
                value: 1,
                comparand: 0)
            != 0)
        {
            Environment.FailFast(message: "[graphics] R14 experimental draw cannot be resubmitted without reset.");
        }

        if (EnableCompactIndexedUpload
            && EnableNarrowVertexReads
            && !EnableColorFlow
            && upload.IndexedColor
            && upload.Indexed is { } compactPlan
            && TryPrepareCompactIndexedColorUpload(
                upload: upload,
                plan: compactPlan))
        {
            return;
        }

        Span<byte> token = stackalloc byte[16];
        Span<byte> recheck = stackalloc byte[16];

        var plan = upload.Indexed;
        var capacity = upload.Capacity;

        var rented = capacity is > RectangleStackSnapshotLimit and <= 4 * 1024 * 1024
            ? ArrayPool<byte>.Shared.Rent(minimumLength: capacity)
            : null;

        try
        {
            var snapshot = capacity <= RectangleStackSnapshotLimit
                ? stackalloc byte[capacity]
                : rented == null
                    ? new byte[capacity]
                    : rented.AsSpan(
                        start: 0,
                        length: capacity);

            snapshot.Clear();

            var vertexBytes = plan?.VertexBytes ?? upload.NonIndexedVertexBytes;

            token.Clear();

            if (!TryReadGuestMemory(
                    address: upload.Table,
                    destination: token)
                || BinaryPrimitives.ReadUInt32LittleEndian(source: token) != ConstantTag)
            {
                RefuseDeferredDraw(
                    reason: $"R14/R22/R23 submission-time descriptor is not an IRXC CBV token; "
                    + $"tag=0x{BinaryPrimitives.ReadUInt32LittleEndian(source: token):X8}.");
            }

            var constants = BinaryPrimitives.ReadUInt64LittleEndian(source: token[8..]);

            var vertices = snapshot.Slice(
                start: RectangleVertexOffset,
                length: vertexBytes);

            var readOffset = 0;
            var readBytes = vertexBytes;

            if (plan != null)
            {
                var indices = snapshot.Slice(
                    start: plan.IndexOffset,
                    length: plan.IndexBytes);

                if (!TryReadGuestMemory(
                        address: plan.IndexAddress,
                        destination: indices))
                {
                    RefuseDeferredDraw(reason: "R26 submission-time index source unreadable.");
                }

                if (!TryGetVertexRange(
                        plan: plan,
                        indices: indices,
                        byteOffset: out var referencedOffset,
                        byteCount: out var referencedBytes))
                {
                    RefuseDeferredDraw(
                        reason: "R26 submission-time index source unreadable or index out of range.");
                }

                // Only the recognized indexed-color shaders use this narrower read.
                // They fetch vertex attributes through IA; the original VB origin,
                // index contents, and base vertex remain unchanged.
                if (EnableNarrowVertexReads && upload.IndexedColor)
                {
                    readOffset = referencedOffset;

                    readBytes = referencedBytes;
                }
            }

            if (!TryReadGuestMemory(
                    address: upload.Vertex + (ulong)readOffset,
                    destination: vertices.Slice(
                        start: readOffset,
                        length: readBytes)))
            {
                RefuseDeferredDraw(reason: "R26 submission-time vertex source unreadable.");
            }

            var requiredBytes = upload.ConstantBytes;

            if (upload.IndexedArray)
            {
                if (plan == null
                    || !TryConstantExtent(
                        plan: plan,
                        vertices: vertices,
                        indices: snapshot.Slice(
                            start: plan.IndexOffset,
                            length: plan.IndexBytes),
                        bytes: out requiredBytes))
                {
                    RefuseDeferredDraw(reason: "R23 cannot determine indexed constant extent.");
                }
            }

            var declaredBytes = BinaryPrimitives.ReadUInt32LittleEndian(source: token[4..]);

            if (constants == 0
                || declaredBytes < (uint)requiredBytes
                || constants > ulong.MaxValue - (ulong)requiredBytes
                || !TryReadGuestMemory(
                    address: constants,
                    destination: snapshot.Slice(
                        start: upload.ConstantOffset,
                        length: requiredBytes))
                || !TryReadGuestMemory(
                    address: upload.Table,
                    destination: recheck)
                || !token.SequenceEqual(other: recheck))
            {
                RefuseDeferredDraw(
                    reason: $"R14/R22/R23 constant source unreadable or changed; "
                    + $"declared={declaredBytes}, required={requiredBytes}.");
            }

            if (EnableColorFlow && plan == null && upload.DualMask == null)
            {
                var observation = Interlocked.Increment(location: ref _rectangleInputReports);

                if (observation <= 4 || (observation <= 64 && (observation & (observation - 1)) == 0))
                {
                    var sampledTexelBlock = snapshot.Slice(
                        start: 32,
                        length: 16);

                    var multiplier = FormattableString.Invariant(
                        formattable:
                        $"({BinaryPrimitives.ReadSingleLittleEndian(source: sampledTexelBlock):G9}, {BinaryPrimitives.ReadSingleLittleEndian(source: sampledTexelBlock[4..]):G9}, {BinaryPrimitives.ReadSingleLittleEndian(source: sampledTexelBlock[8..]):G9}, {BinaryPrimitives.ReadSingleLittleEndian(source: sampledTexelBlock[12..]):G9})");

                    var sampleBytes = Math.Min(
                        val1: vertexBytes,
                        val2: (int)upload.Stride * 3);

                    Console.Error.WriteLine(
                        value:
                        $"[graphics] IRX-GFX-INPUT-R21: R14 observation={observation}, CBV multiplier={multiplier}, stride={upload.Stride}, firstRectangle={Convert.ToHexString(bytes: vertices[..sampleBytes])}.");
                }
            }

            if (upload.IndexedColor && !upload.IndexedArray && plan != null && EnableColorFlow)
            {
                var observation = Interlocked.Increment(location: ref _indexedLayoutReports);

                if (observation <= 4 || (observation <= 64 && (observation & (observation - 1)) == 0))
                {
                    var indices = snapshot.Slice(
                        start: plan.IndexOffset,
                        length: plan.IndexBytes);

                    var firstIndex = plan.IndexFormat == 57
                        ? BinaryPrimitives.ReadUInt16LittleEndian(source: indices)
                        : BinaryPrimitives.ReadUInt32LittleEndian(source: indices);

                    var effective = firstIndex + plan.BaseVertex;
                    var vertexOffset = checked(RectangleVertexOffset + (int)(effective * plan.VertexStride));

                    var firstVertex = snapshot.Slice(
                        start: vertexOffset,
                        length: 16);

                    Console.Error.WriteLine(
                        value: $"[graphics] IRX-GFX-INPUT-R22: observation={observation}, "
                        + $"firstIndex={firstIndex}, effectiveVertex={effective}, firstVertex={Convert.ToHexString(bytes: firstVertex)}, "
                        + $"CBV{requiredBytes}={Convert.ToHexString(bytes: snapshot[..requiredBytes])}.");
                }
            }

            if (upload.IndexedArray && EnableColorFlow)
            {
                var observation = Interlocked.Increment(location: ref _indexedConstantReports);

                if (observation <= 4 || (observation <= 64 && (observation & (observation - 1)) == 0))
                {
                    Console.Error.WriteLine(
                        value: $"[graphics] IRX-GFX-INPUT-R23: observation={observation}, "
                        + $"CBV declared={declaredBytes}, referencedExtent={requiredBytes}, blocks={requiredBytes / 64}.");
                }
            }

            var noRead = default(HostRange);

            void* mapped = null;

            var hostUpload = upload.Slice.Host;

            var resultCode = ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(
                value: hostUpload,
                index: 8))(
                hostUpload,
                0,
                &noRead,
                &mapped);

            if (resultCode < 0 || mapped == null)
            {
                Environment.FailFast(message: $"[graphics] R14 host upload Map HRESULT=0x{resultCode:X8}.");
            }

            var written = default(HostRange);
            var copiedBytes = capacity;
            var sparse = EnableSparseUpload && EnableNarrowVertexReads && upload.IndexedColor && plan != null;

            try
            {
                var destination = new Span<byte>(
                    pointer: (byte*)mapped + upload.Slice.Offset,
                    length: capacity);

                if (sparse && plan != null)
                {
                    // The recognized indexed-color shaders only read IA attributes
                    // and their CBV. Preserve original GPU addresses and index/base
                    // vertex semantics; publish all potentially addressable CBV bytes.
                    var constantExtent = upload.ConstantBytes;
                    var vertexOffset = checked(RectangleVertexOffset + readOffset);

                    snapshot
                        .Slice(
                            start: vertexOffset,
                            length: readBytes)
                        .CopyTo(
                            destination: destination.Slice(
                                start: vertexOffset,
                                length: readBytes));

                    snapshot
                        .Slice(
                            start: plan.IndexOffset,
                            length: plan.IndexBytes)
                        .CopyTo(
                            destination: destination.Slice(
                                start: plan.IndexOffset,
                                length: plan.IndexBytes));

                    snapshot
                        .Slice(
                            start: upload.ConstantOffset,
                            length: constantExtent)
                        .CopyTo(
                            destination: destination.Slice(
                                start: upload.ConstantOffset,
                                length: constantExtent));

                    copiedBytes = checked(readBytes + plan.IndexBytes + constantExtent);
                }
                else
                {
                    snapshot.CopyTo(destination: destination);
                }

                // D3D12 Unmap takes one contiguous written range, so conservatively
                // report the enclosing range even when copies were sparse.
                written.Begin = (nuint)upload.Slice.Offset;
                written.End = written.Begin + (nuint)capacity;
            }
            finally
            {
                ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)Slot(
                    value: hostUpload,
                    index: 9))(
                    hostUpload,
                    0,
                    &written);
            }

            if (upload.DualMask is { } dualMask)
            {
                PrepareDualMaskTextures(
                    queue: queue,
                    bindings: dualMask,
                    ordered: ordered);
            }

            if (sparse)
            {
                var observation = Interlocked.Increment(location: ref _sparseUploads);

                if (observation <= 4 || (observation & (observation - 1)) == 0)
                {
                    Console.Error.WriteLine(
                        value:
                        $"[performance] IRX-R29-UPLOAD: observation={observation}; copiedBytes={copiedBytes}; allocatedBytes={capacity}.");
                }
            }

            if (plan != null && upload.IndexedColor && EnableNarrowVertexReads)
            {
                var observation = Interlocked.Increment(location: ref _vertexReads);

                if (observation <= 4 || (observation & (observation - 1)) == 0)
                {
                    Console.Error.WriteLine(
                        value:
                        $"[performance] IRX-R26-VERTEX: observation={observation}; guestReadBytes={readBytes}; fullViewBytes={vertexBytes}; offset={readOffset}; hostUploadBytes={capacity}.");
                }
            }

            TraceGraphicsSuccess(
                message:
                $"[graphics] IRX-GFX-DRAW-R14: UPLOADED {vertexBytes} vertex bytes and {requiredBytes} CBV bytes.");

            if (plan != null)
            {
                var stage = upload.IndexedArray
                    ? "R23"
                    : upload.IndexedColor
                        ? "R22"
                        : "R20";

                TraceGraphicsSuccess(
                    message:
                    $"[graphics] IRX-GFX-INDEX-{stage}: UPLOADED {plan.IndexBytes} index bytes; all referenced vertices within view.");
            }
        }
        finally
        {
            if (rented != null)
            {
                ArrayPool<byte>.Shared.Return(
                    array: rented,
                    clearArray: true);
            }
        }
    }

    private static bool TryConstantExtent(
        IndexedUploadPlan plan,
        ReadOnlySpan<byte> vertices,
        ReadOnlySpan<byte> indices,
        out int bytes,
        int vertexOffset = 0)
    {
        bytes = 0;

        if (plan.VertexStride != 16
            || vertexOffset < 0
            || vertexOffset > plan.VertexBytes
            || vertexOffset % 16 != 0
            || vertices.Length > plan.VertexBytes - vertexOffset
            || !ValidateIndices(
                plan: plan,
                indices: indices))
        {
            return false;
        }

        var size = plan.IndexFormat == 57
            ? 2
            : 4;

        for (var offset = 0; offset < indices.Length; offset += size)
        {
            var raw = size == 2
                ? BinaryPrimitives.ReadUInt16LittleEndian(source: indices[offset..])
                : BinaryPrimitives.ReadUInt32LittleEndian(source: indices[offset..]);

            var effective = raw + plan.BaseVertex;
            var blueOffset = effective * 16 + 6 - vertexOffset;

            if (blueOffset < 0 || blueOffset >= vertices.Length)
            {
                return false;
            }

            var blue = vertices[index: (int)blueOffset];

            bytes = Math.Max(
                val1: bytes,
                val2: (blue + 1) * 64);
        }

        return bytes is > 0 and <= RectangleConstantArrayBytes;
    }

    private static void VerifyConstantExtent()
    {
        var plan = new IndexedUploadPlan(
            IndexAddress: 0x1000,
            IndexFormat: 57,
            VertexBytes: 48,
            VertexStride: 16,
            IndexOffset: 304,
            IndexBytes: 6,
            Capacity: 310,
            BaseVertex: -1);

        Span<byte> vertices = stackalloc byte[48];

        vertices.Clear();

        vertices[index: 6] = 5;

        vertices[index: 22] = 255;

        vertices[index: 38] = 8;

        if (!TryConstantExtent(
                plan: plan,
                vertices: vertices,
                indices: [1, 0, 3, 0, 1, 0],
                bytes: out var small)
            || small != 576
            || !TryConstantExtent(
                plan: plan,
                vertices: vertices,
                indices: [2, 0, 3, 0, 1, 0],
                bytes: out var large)
            || large != RectangleConstantArrayBytes
            || TryConstantExtent(
                plan: plan,
                vertices: vertices,
                indices: [0, 0, 1, 0, 2, 0],
                bytes: out var _)
            || !TryConstantExtent(
                plan: plan,
                vertices: vertices[16..],
                indices: [2, 0, 3, 0, 2, 0],
                bytes: out var compact,
                vertexOffset: 16)
            || compact != RectangleConstantArrayBytes
            || TryConstantExtent(
                plan: plan,
                vertices: vertices[16..],
                indices: [1, 0, 2, 0, 1, 0],
                bytes: out var _,
                vertexOffset: 16))
        {
            throw new InvalidOperationException(message: "R23 indexed constant extent regression failed.");
        }

        Console.WriteLine(value: "[graphics-probe] R23 indexed color constant extent passed (CPU only).");
    }

    private static void VerifyRectangleDepthState()
    {
        var depth = new byte[64];
        var format = new byte[8];

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: depth,
            value: 21);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: depth.AsSpan(start: 4),
            value: 1);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: depth.AsSpan(start: 8),
            value: 1);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: depth.AsSpan(start: 12),
            value: 2);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: format,
            value: 16);

        var metadata = new GraphicsPipelineMetadata(
            Root: 0,
            Shaders: [],
            State:
            [
                new PipelineStateRecord(
                    Kind: 21,
                    Bytes: depth),
                new PipelineStateRecord(
                    Kind: 16,
                    Bytes: format)
            ],
            IsStream: true,
            CompleteStream: true);

        if (!DepthTargetPolicy.TryGetHostState(
                guest: metadata,
                depthBound: false,
                host: out var host)
            || !HasDisabledDepthStencil(pipeline: host)
            || BinaryPrimitives.ReadUInt32LittleEndian(
                source: host
                    .State[index: 0]
                    .Bytes.AsSpan(start: 8))
            != 0
            || BinaryPrimitives.ReadUInt32LittleEndian(source: depth.AsSpan(start: 4)) != 1
            || BinaryPrimitives.ReadUInt32LittleEndian(source: depth.AsSpan(start: 8)) != 1
            || DepthTargetPolicy.TryGetHostState(
                guest: metadata,
                depthBound: true,
                host: out var _))
        {
            throw new InvalidOperationException(message: "Rectangle depthless pipeline normalization failed.");
        }

        foreach (var unsupportedStateOffset in new[] { 16, 56 })
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: depth.AsSpan(start: unsupportedStateOffset),
                value: 1);

            if (DepthTargetPolicy.TryGetHostState(
                    guest: metadata,
                    depthBound: false,
                    host: out var _))
            {
                throw new InvalidOperationException(
                    message: "Rectangle depthless pipeline accepted active stencil or depth bounds.");
            }

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: depth.AsSpan(start: unsupportedStateOffset),
                value: 0);
        }

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: format.AsSpan(start: 4),
            value: 20);

        if (!DepthTargetPolicy.TryGetHostState(
                guest: metadata,
                depthBound: true,
                host: out host)
            || !ReferenceEquals(
                objA: metadata,
                objB: host)
            || DepthTargetPolicy.TryGetHostState(
                guest: metadata,
                depthBound: false,
                host: out var _))
        {
            throw new InvalidOperationException(message: "Rectangle typed depth target was improperly normalized.");
        }

        Console.WriteLine(
            value: "[graphics-probe] Rectangle depth target and pipeline normalization passed (CPU only).");
    }

    private static void VerifyDepthlessIndexedColorOutput()
    {
        const uint alphaOnly = HostTextureViewFormats.A8Unorm;
        const uint rgba = HostTextureViewFormats.Rgba8Unorm;
        var guest = CreateAlphaVertexFetchProbeState();

        var depth = guest.State.Single(predicate: static record => record.Kind == 21)
            .Bytes;

        var targets = guest.State.Single(predicate: static record => record.Kind == 15)
            .Bytes;

        if (TryPrepareRectangleHostState(
                guest: guest,
                colorFormat: alphaOnly,
                indexedColor: true,
                depthBound: false,
                host: out var _))
        {
            throw new InvalidOperationException(message: "Indexed A8 pipeline accepted active guest depth.");
        }

        depth
            .AsSpan(
                start: 4,
                length: 8)
            .Clear();

        if (!TryPrepareRectangleHostState(
                guest: guest,
                colorFormat: alphaOnly,
                indexedColor: true,
                depthBound: false,
                host: out var host)
            || !ReferenceEquals(
                objA: guest,
                objB: host)
            || TryPrepareRectangleHostState(
                guest: guest,
                colorFormat: alphaOnly,
                indexedColor: false,
                depthBound: false,
                host: out var _)
            || TryPrepareRectangleHostState(
                guest: guest,
                colorFormat: alphaOnly,
                indexedColor: true,
                depthBound: true,
                host: out var _)
            || TryPrepareRectangleHostState(
                guest: guest,
                colorFormat: rgba,
                indexedColor: false,
                depthBound: false,
                host: out var _))
        {
            throw new InvalidOperationException(message: "Indexed A8 PSO output or depth contract changed.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: targets.AsSpan(start: 8),
            value: rgba);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: targets.AsSpan(start: 36),
            value: 2);

        if (TryPrepareRectangleHostState(
                guest: guest,
                colorFormat: alphaOnly,
                indexedColor: true,
                depthBound: false,
                host: out var _))
        {
            throw new InvalidOperationException(message: "Indexed A8 pipeline accepted an additional color target.");
        }

        Console.WriteLine(value: "[graphics-probe] Depthless A8 indexed color output policy passed (CPU only).");
    }

    private static void VerifyVertexInputLayout()
    {
        VerifyIndexedUpload();
        VerifyRectangleUploadPlacement();
        VerifyConstantExtent();
        VerifyRectangleDepthState();
        VerifyDepthlessIndexedColorOutput();

        var view = new RecordedBufferView { Address = 0x10000, Size = 192, FormatOrStride = 24 };

        if (!TryGetRectangleVertexRange(
                vertex: view,
                first: 2,
                count: 6,
                range: out var range)
            || range != (0x10030UL, 144)
            || TryGetRectangleVertexRange(
                vertex: view,
                first: 3,
                count: 6,
                range: out var _)
            || TryGetRectangleVertexRange(
                vertex: view,
                first: 2,
                count: 5,
                range: out var _)
            || TryGetRectangleVertexRange(
                vertex: view with { Address = (ulong)nint.MaxValue - 40 },
                first: 2,
                count: 6,
                range: out var _))
        {
            throw new InvalidOperationException(
                message: "Non-indexed rectangle source range or first-vertex rebasing failed.");
        }

        VertexInputElement[] sample =
        [
            new(
                Name: "POSITION",
                Index: 0,
                Format: 6,
                Slot: 0,
                Offset: 0,
                Class: 0,
                Step: 0),
            new(
                Name: "COLOR",
                Index: 0,
                Format: 28,
                Slot: 0,
                Offset: uint.MaxValue,
                Class: 0,
                Step: 0),
            new(
                Name: "TEXCOORD",
                Index: 0,
                Format: 16,
                Slot: 0,
                Offset: uint.MaxValue,
                Class: 0,
                Step: 0)
        ];

        if (sizeof(NativeVertexInputElement) != 32
            || !TryNormalizeRectangleLayout(
                input: sample,
                stride: 24,
                elements: out var resolved)
            || resolved[1].Offset != 12
            || resolved[2].Offset != 16
            || TryNormalizeRectangleLayout(
                input: sample,
                stride: 23,
                elements: out var _)
            || HostRasterTopology(guest: 17) != 4
            || HostRasterTopology(guest: 4) != 4)
        {
            throw new InvalidOperationException(message: "R14 input-layout or topology regression failed.");
        }

        VertexInputElement[] indexedSample =
        [
            new(
                Name: "COLOR",
                Index: 0,
                Format: 28,
                Slot: 0,
                Offset: 0,
                Class: 0,
                Step: 0),
            new(
                Name: "COLOR",
                Index: 1,
                Format: 28,
                Slot: 0,
                Offset: 4,
                Class: 0,
                Step: 0),
            new(
                Name: "POSITION",
                Index: 0,
                Format: 16,
                Slot: 0,
                Offset: 8,
                Class: 0,
                Step: 0)
        ];

        if (!TryNormalizeIndexedRectangleLayout(
                input: indexedSample,
                stride: 16,
                elements: out var indexedElements)
            || indexedElements[1].Index != 1
            || TryNormalizeIndexedRectangleLayout(
                input: indexedSample,
                stride: 15,
                elements: out var _))
        {
            throw new InvalidOperationException(message: "R22 indexed color input layout regression failed.");
        }

        indexedSample[1] = indexedSample[1] with
        {
            Index = 0
        };

        if (TryNormalizeIndexedRectangleLayout(
                input: indexedSample,
                stride: 16,
                elements: out var _))
        {
            throw new InvalidOperationException(message: "R22 duplicated COLOR semantic accepted.");
        }

        Console.WriteLine(value: "[graphics-probe] R22 indexed color input layout validation passed (CPU only).");

        if (OperatingSystem.IsWindows())
        {
            Span<byte> semantic = stackalloc byte[9];

            "POSITION\0"u8.CopyTo(destination: semantic);

            fixed (byte* name = semantic)
            {
                var native = new NativeVertexInputElement { Name = (nint)name, Format = 6 };

                if (!TryReadVertexInputLayout(
                        address: (nuint)(&native),
                        count: 1,
                        elements: out var copied)
                    || copied is not { Length: 1 })
                {
                    throw new InvalidOperationException(message: "R14 input descriptor deep copy failed.");
                }

                native.Format = 28;

                semantic[index: 0] = (byte)'X';

                if (copied[0].Name != "POSITION" || copied[0].Format != 6)
                {
                    throw new InvalidOperationException(message: "R14 input descriptor retained mutable guest state.");
                }
            }
        }

        Console.WriteLine(
            value: "[graphics-probe] R14 rectangle input layout and topology validation passed (CPU only).");
    }
}
