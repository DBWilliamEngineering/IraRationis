// /*
//  * @file GraphicsPipelines.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\GraphicsPipelines.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Shaders.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static readonly Dictionary<nint, GraphicsPipelineMetadata> GraphicsPipelines = new();

    private static long _graphicsCreated;

    private static void RegisterGraphicsPipelineMethods(
        nint* device)
    {
        if (sizeof(ShaderBytecode) != 16
            || sizeof(GraphicsDescription) != 88
            || sizeof(PipelineStreamDescription) != 16)
        {
            throw new InvalidOperationException(message: "Unexpected graphics pipeline ABI layout.");
        }

        device[10] =
            (nint)(delegate* unmanaged[Stdcall]<nint, GraphicsDescription*, Guid*, nint*, int>)&CreateGraphicsPipeline;

        device[86] =
            (nint)(delegate* unmanaged[Stdcall]<nint, PipelineStreamDescription*, Guid*, nint*, int>)
            &CreatePipelineStateStream;
    }

    private static int StreamRecordSize(
        uint kind)
    {
        return kind switch
        {
            0 or 17 => 16,
            >= 1 and <= 6 or 12 or 19 or 23 or 24 => 24,
            7 or 15 => 40,
            8 => 336,
            10 => 48,
            11 => 56,
            21 => 64,
            22 => 32,
            9 or 13 or 14 or 16 or 18 or 20 => 8,
            var _ => 0
        };
    }

    private static bool IsShaderRecord(
        uint kind)
    {
        return kind is >= 1 and <= 6 or 23 or 24;
    }

    private static bool IsPointerFreeState(
        uint kind)
    {
        return kind is 8 or 9 or 10 or 11 or 13 or 14 or 15 or 16 or 17 or 18 or 20 or 21;
    }

    // Only semantically empty pointer-bearing state may be omitted. Cached
    // guest PSO data is a performance hint, not executable host state.
    private static bool IsOmittablePipelineState(
        uint kind,
        ReadOnlySpan<byte> bytes)
    {
        return kind switch
        {
            7 => bytes.Length == 40
                && BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[16..]) == 0
                && BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[32..]) == 0
                && BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[36..]) == 0,
            12 => bytes.Length == 24 && BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[16..]) == 0,
            19 => bytes.Length == 24,
            22 => bytes.Length == 32
                && BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[8..]) == 0
                && BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[24..]) == 0,
            var _ => false
        };
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int CreateGraphicsPipeline(
        nint self,
        GraphicsDescription* description,
        Guid* iid,
        nint* output)
    {
        if (output != null)
        {
            *output = 0;
        }

        if (description == null)
        {
            return InvalidArgument;
        }

        Span<ShaderBytecode> stages =
        [
            description->Vertex, description->Pixel, description->Domain, description->Hull, description->Geometry
        ];

        ReadOnlySpan<uint> kinds = [1, 2, 3, 4, 5];

        return StoreGraphicsPipeline(
            root: description->Root,
            stages: stages,
            kinds: kinds,
            records: [],
            stream: false,
            complete: false,
            iid: iid,
            output: output);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int CreatePipelineStateStream(
        nint self,
        PipelineStreamDescription* description,
        Guid* iid,
        nint* output)
    {
        if (output != null)
        {
            *output = 0;
        }

        if (description == null
            || description->Stream == null
            || description->Size == 0
            || description->Size > 1024 * 1024)
        {
            return InvalidArgument;
        }

        Span<ShaderBytecode> stages = stackalloc ShaderBytecode[8];

        Span<uint> kinds = stackalloc uint[8];

        var count = 0;
        var root = (nint)0;
        var complete = true;

        string? incompleteReason = null;

        VertexInputElement[]? inputLayout = null;

        var seen = 0U;

        try
        {
            var records = new List<PipelineStateRecord>();
            var length = (int)description->Size;
            var offset = 0;

            while (offset < length)
            {
                if (length - offset < 8)
                {
                    return InvalidArgument;
                }

                var address = description->Stream + offset;
                var kind = Unsafe.ReadUnaligned<uint>(source: address);
                var size = StreamRecordSize(kind: kind);

                if (size == 0)
                {
                    // Upstream stops at unknown subobjects; never guess their lengths.
                    Console.Error.WriteLine(
                        value:
                        $"[graphics] Pipeline stream: unknown subobject {kind} at {offset}; remainder not captured.");

                    complete = false;

                    incompleteReason ??= $"unknown subobject {kind} at byte {offset}";

                    break;
                }

                if (size > length - offset)
                {
                    return InvalidArgument;
                }

                var bit = 1U << (int)kind;

                if ((seen & bit) != 0)
                {
                    complete = false;

                    incompleteReason ??= $"duplicate subobject {kind} at byte {offset}";
                }

                seen |= bit;

                if (kind == 0)
                {
                    root = Unsafe.ReadUnaligned<nint>(source: address + 8);
                }
                else if (IsShaderRecord(kind: kind))
                {
                    if (count == stages.Length
                        || kinds[..count]
                            .Contains(value: kind))
                    {
                        return InvalidArgument;
                    }

                    stages[index: count] = Unsafe.ReadUnaligned<ShaderBytecode>(source: address + 8);

                    kinds[index: count++] = kind;
                }
                else if (IsPointerFreeState(kind: kind))
                {
                    records.Add(
                        item: new PipelineStateRecord(
                            Kind: kind,
                            Bytes: new ReadOnlySpan<byte>(
                                pointer: address,
                                length: size).ToArray()));
                }
                else if (kind == 12)
                {
                    // Deep-copy the descriptor array and names while the creation arguments are valid.
                    // Never retain the guest's pointer-bearing record itself.
                    if (!TryReadVertexInputLayout(
                            address: Unsafe.ReadUnaligned<ulong>(source: address + 8),
                            count: Unsafe.ReadUnaligned<uint>(source: address + 16),
                            elements: out inputLayout))
                    {
                        complete = false;

                        incompleteReason ??= $"invalid input layout at byte {offset}";
                    }
                }
                else if (!IsOmittablePipelineState(
                             kind: kind,
                             bytes: new ReadOnlySpan<byte>(
                                 pointer: address,
                                 length: size)))
                {
                    complete = false;

                    incompleteReason ??= $"untranslated pointer-bearing subobject {kind} at byte {offset}";
                }

                offset += size;
            }

            return StoreGraphicsPipeline(
                root: root,
                stages: stages[..count],
                kinds: kinds[..count],
                records: records,
                stream: true,
                complete: complete,
                iid: iid,
                output: output,
                incompleteReason: incompleteReason,
                inputLayout: inputLayout);
        }
        catch (OutOfMemoryException)
        {
            return OutOfMemory;
        }
    }

    private static int StoreGraphicsPipeline(
        nint root,
        ReadOnlySpan<ShaderBytecode> stages,
        ReadOnlySpan<uint> kinds,
        List<PipelineStateRecord> records,
        bool stream,
        bool complete,
        Guid* iid,
        nint* output,
        string? incompleteReason = null,
        VertexInputElement[]? inputLayout = null,
        bool entityMaskClearDepth = false)
    {
        if (iid == null
            || (*iid != PipelineId
                && *iid != UnknownId
                && *iid != ObjectId
                && *iid != ChildId
                && *iid != PageableId))
        {
            return NoInterface;
        }

        if (root != 0 && !IsRootSignature(value: root))
        {
            return InvalidArgument;
        }

        foreach (var stage in stages)
        {
            if (stage.Size > MaximumComputeShaderBytes || (stage.Size != 0 && stage.Code == null))
            {
                return InvalidArgument;
            }
        }

        if (output == null)
        {
            return 1;
        }

        PipelineObject* pipeline = null;

        List<PipelineShader>? retained = null;

        var rootRetained = false;
        var published = false;
        var admittedEntityMask = entityMaskClearDepth;

        try
        {
            retained = [with(capacity: stages.Length)];

            pipeline = (PipelineObject*)NativeMemory.AllocZeroed(byteCount: (nuint)sizeof(PipelineObject));

            pipeline->Header.Table = _pipelineTable;

            pipeline->Header.References = 1;

            Span<byte> digest = stackalloc byte[32];

            lock (PipelineGate)
            {
                for (var index = 0; index < stages.Length; index++)
                {
                    var stage = stages[index: index];

                    if (stage.Size == 0)
                    {
                        continue;
                    }

                    var bytes = new ReadOnlySpan<byte>(
                        pointer: stage.Code,
                        length: (int)stage.Size);

                    _ = SHA256.HashData(
                        source: bytes,
                        destination: digest);

                    var hash = Convert.ToHexString(bytes: digest);

                    if (!ComputeShaders.TryGetValue(
                            key: hash,
                            value: out var shader))
                    {
                        if (_retainedComputeBytes + bytes.Length > MaximumRetainedComputeBytes)
                        {
                            return OutOfMemory;
                        }

                        shader = new ComputeShaderContainer(bytes: [.. bytes]);

                        var reference = new PipelineShader(
                            Stage: kinds[index: index],
                            Hash: hash,
                            Container: shader);

                        ComputeShaders.Add(
                            key: hash,
                            value: shader);

                        _retainedComputeBytes += shader.Bytes.Length;

                        shader.References++;

                        retained.Add(item: reference);
                    }
                    else
                    {
                        if (!bytes.SequenceEqual(other: shader.Bytes))
                        {
                            return InvalidArgument;
                        }

                        var reference = new PipelineShader(
                            Stage: kinds[index: index],
                            Hash: hash,
                            Container: shader);

                        shader.References++;

                        retained.Add(item: reference);
                    }
                }

                if (root != 0)
                {
                    _ = Retain(value: root);

                    rootRetained = true;
                }

                admittedEntityMask = entityMaskClearDepth
                    || IsOrdinaryEntityMaskPipeline(
                        root: root,
                        shaders: retained,
                        records: records,
                        stream: stream,
                        complete: complete,
                        input: inputLayout);

                GraphicsPipelines.Add(
                    key: (nint)pipeline,
                    value: new GraphicsPipelineMetadata(
                        Root: root,
                        Shaders: retained,
                        State: records,
                        IsStream: stream,
                        CompleteStream: complete,
                        IncompleteReason: incompleteReason,
                        InputLayout: inputLayout,
                        EntityMaskClearDepth: admittedEntityMask));

                LiveObjects[key: (nint)pipeline] = _pipelineTable;

                published = true;
            }

            *output = (nint)pipeline;

            if (admittedEntityMask && !entityMaskClearDepth)
            {
                TraceGraphicsSuccess(message: "[graphics] Ordinary EntityMask clear and depth-copy pipeline admitted.");
            }

            if (PipelineInventoryDirectory != null)
            {
                foreach (var reference in retained)
                {
                    InventoryPipelineShader(
                        kind: $"graphics-{reference.Stage}",
                        hash: reference.Hash,
                        bytes: reference.Container.Bytes,
                        root: root);
                }

                CaptureGuestGraphicsDefinition(
                    root: root,
                    shaders: retained,
                    records: records,
                    stream: stream,
                    complete: complete,
                    input: inputLayout);
            }

            var created = Interlocked.Increment(location: ref _graphicsCreated);

            if (created <= 8 || (created & (created - 1)) == 0)
            {
                Console.WriteLine(
                    value:
                    $"[graphics] Graphics pipeline #{created}: stages={retained.Count}, stream={stream}, stateComplete={complete} (CPU metadata only; no host pipeline).");
            }

            return 0;
        }
        catch (OutOfMemoryException) when (!published)
        {
            return OutOfMemory;
        }
        finally
        {
            if (!published)
            {
                lock (PipelineGate)
                {
                    if (pipeline != null)
                    {
                        _ = GraphicsPipelines.Remove(key: (nint)pipeline);

                        _ = LiveObjects.TryRemove(
                            key: (nint)pipeline,
                            value: out var _);
                    }

                    if (retained != null)
                    {
                        foreach (var reference in retained)
                        {
                            DropShader(
                                hash: reference.Hash,
                                shader: reference.Container);
                        }
                    }
                }

                if (rootRetained)
                {
                    _ = Drop(value: root);
                }

                NativeMemory.Free(ptr: pipeline);
            }
        }
    }
}
