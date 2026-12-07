using System.Collections.Immutable;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Queries.Models;
using IraRationis.Graphics.Resources.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    // Query metadata is deliberately not a substitute for a native query result.
    // Use only desktop-compatible query kinds with an independently checked extent.
    private const uint MaximumRecordedNativeQueries = 65536;

    private const ulong MaximumRecordedQueryReadbackBytes = 8UL << 20;

    private const uint OcclusionHeapKind = 0;

    private const uint TimestampHeapKind = 1;

    private const uint OcclusionQueryKind = 0;

    private const uint BinaryOcclusionQueryKind = 1;

    private const uint TimestampQueryKind = 2;

    private static bool SupportsNativeQuery(
        uint heapKind,
        uint queryKind)
    {
        return (heapKind, queryKind) is (OcclusionHeapKind, OcclusionQueryKind or BinaryOcclusionQueryKind)
            or (TimestampHeapKind, TimestampQueryKind);
    }

    private static bool TryGetNativeQueryRecording(
        nint self,
        RecordedCommandState state,
        nint heap,
        uint kind,
        uint index,
        out NativeQueryRecording? recording)
    {
        recording = null;

        if (_host == null
            || Host(value: self) == 0
            || *(uint*)(self + 0x10) != 0
            || !IsQueryHeap(value: heap))
        {
            return false;
        }

        var description = ((QueryHeapObject*)heap)->Description;

        // Occlusion results cannot be treated as complete when the exploratory
        // renderer may have intentionally omitted the covered geometry.
        if (!SupportsNativeQuery(
                heapKind: description.Kind,
                queryKind: kind)
            || (AllowIncompleteOperations && kind != TimestampQueryKind)
            || description.Nodes > 1
            || description.Count == 0
            || index >= description.Count)
        {
            return false;
        }

        if (state.NativeQueries is { } existing
            && existing.TryGetValue(
                key: heap,
                value: out recording))
        {
            return true;
        }

        if (state.NativeQueryCapacity > MaximumRecordedNativeQueries
            || description.Count > MaximumRecordedNativeQueries - state.NativeQueryCapacity)
        {
            return false;
        }

        // Same 12-byte query description layout as the host ABI. Host node mask
        // zero selects the single-node desktop device. Slot 39 is CreateQueryHeap.
        description.Nodes = 0;

        var iid = QueryHeapId;

        nint native = 0;

        var result = ((delegate* unmanaged[Stdcall]<nint, QueryHeapDescription*, Guid*, nint*, int>)Slot(
            value: (nint)_host,
            index: 39))(
            (nint)_host,
            &description,
            &iid,
            &native);

        if (result < 0 || native == 0)
        {
            if (native != 0)
            {
                _ = HostRelease(value: native);
            }

            return false;
        }

        var created = new NativeQueryRecording(
            host: native,
            kind: description.Kind,
            count: description.Count);

        (state.NativeQueries ??=
                new Dictionary<nint, NativeQueryRecording>())
            .Add(
                key: heap,
                value: created);

        state.HostViews.Add(item: native);
        state.RetainObject(value: heap);
        state.NativeQueryCapacity += description.Count;
        recording = created;

        return true;
    }

    private static bool TryRecordNativeQuery(
        nint self,
        nint heap,
        uint kind,
        uint index,
        bool begin)
    {
        var state = StateFor(self: self);

        if ((begin && kind == TimestampQueryKind)
            || !TryGetNativeQueryRecording(
                self: self,
                state: state,
                heap: heap,
                kind: kind,
                index: index,
                recording: out var query)
            || query is null)
        {
            return false;
        }

        var nativeList = (ID3D12GraphicsCommandList*)Host(value: self);
        var nativeHeap = (ID3D12QueryHeap*)query.Host;
        var queryType = (D3D12_QUERY_TYPE)kind;

        if (begin)
        {
            if (!query.Active.TryAdd(
                    key: index,
                    value: kind))
            {
                return false;
            }

            _ = query.Completed.Remove(key: index);
            state.OpenNativeQueries++;

            RecordHostGpuCommand(
                self: self,
                operation: "BeginQuery");

            nativeList->BeginQuery(
                pQueryHeap: nativeHeap,
                Type: queryType,
                Index: index);

            return true;
        }

        if (kind != TimestampQueryKind)
        {
            if (!query.Active.TryGetValue(
                    key: index,
                    value: out var activeKind)
                || activeKind != kind)
            {
                return false;
            }

            _ = query.Active.Remove(key: index);
            state.OpenNativeQueries--;
        }

        RecordHostGpuCommand(
            self: self,
            operation: "EndQuery");

        nativeList->EndQuery(
            pQueryHeap: nativeHeap,
            Type: queryType,
            Index: index);

        query.Completed[key: index] = kind;

        return true;
    }

    private static bool TryRecordNativeQueryResolve(
        nint self,
        nint heap,
        uint kind,
        uint first,
        uint count,
        nint buffer,
        ulong offset)
    {
        var state = StateFor(self: self);

        if (count == 0)
        {
            return true;
        }

        if (state.OpenNativeQueries != 0
            || offset % sizeof(ulong) != 0
            || state.MemoryBoundaries.Count >= MaximumMemoryOperations
            || state.NativeQueries is not { } queries
            || !queries.TryGetValue(
                key: heap,
                value: out var query)
            || !SupportsNativeQuery(
                heapKind: query.Kind,
                queryKind: kind)
            || first >= query.Count
            || count > query.Count - first
            || !IsResource(value: buffer))
        {
            return false;
        }

        // D3D12 resolves only initialized query slots. The per-recording native
        // heap does not claim results originating in a different recording.
        for (var index = 0U; index < count; index++)
        {
            if (!query.Completed.TryGetValue(
                    key: first + index,
                    value: out var completedKind)
                || completedKind != kind)
            {
                return false;
            }
        }

        var bytes = (ulong)count * sizeof(ulong);
        var destination = (ResourceObject*)buffer;

        if (state.NativeQueryReadbackBytes > MaximumRecordedQueryReadbackBytes
            || bytes > MaximumRecordedQueryReadbackBytes - state.NativeQueryReadbackBytes)
        {
            throw new InvalidOperationException(
                message: "Native query readback budget exceeded.");
        }

        if (!IsOwnedReadbackTarget(
                output: destination,
                offset: offset,
                bytes: bytes))
        {
            throw new InvalidOperationException(
                message: "Native query readback destination ownership rejected.");
        }

        var address = destination->Address + offset;

        lock (GpuWritableBackingGate)
        {
            if (!TryAccessNativeQueryDestination(
                    address: address,
                    bytes: bytes))
            {
                return false;
            }
        }

        nint native = 0;

        var result = CreateHostResource(
            description: HostBufferDescription(bytes: bytes),
            heapKind: (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK,
            state: (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST,
            output: &native);

        Console.Error.WriteLine(
            value: $"[graphics] IRX-NATIVE-QUERY-READBACK: "
            + $"HRESULT=0x{result:X8}; "
            + $"host=0x{native:X}; bytes={bytes}.");

        if (result < 0 || native == 0)
        {
            if (native != 0)
            {
                _ = HostRelease(value: native);
            }

            return false;
        }

        state.HostViews.Add(item: native);
        state.RetainObject(value: buffer);
        state.NativeQueryReadbackBytes += bytes;

        var operation = new NativeQueryReadback(
            HostReadback: native,
            Destination: buffer,
            Generation: destination->Generation,
            Address: destination->Address,
            Offset: offset,
            Bytes: bytes);

        RecordHostGpuCommand(
            self: self,
            operation: "ResolveQueryData");

        ((ID3D12GraphicsCommandList*)Host(value: self))->ResolveQueryData(
            pQueryHeap: (ID3D12QueryHeap*)query.Host,
            Type: (D3D12_QUERY_TYPE)kind,
            StartIndex: first,
            NumQueries: count,
            pDestinationBuffer: (ID3D12Resource*)native,
            AlignedDestinationBufferOffset: 0);

        // Resolve is a real GPU command, so the following existing segment fence
        // establishes completion before publication to authoritative CPU storage.
        SealMemoryBoundary(
            self: self,
            state: state,
            write: null,
            wait: null,
            copy: new DeferredCopy(
                Destination: 0,
                Source: 0,
                Size: 0,
                QueryReadback: operation));

        return true;
    }

    private static void ExecuteNativeQueryReadback(
        nint queue,
        NativeQueryReadback operation)
    {
        if (queue == 0 || _host == null || operation.HostReadback == 0)
        {
            Environment.FailFast(message: "[graphics] Query readback requires a completed native segment.");
        }

        CheckHostResult(
            resultCode: _host->GetDeviceRemovedReason(),
            operation: "query readback device status");

        var range = new HostRange { End = (nuint)operation.Bytes };
        void* mapped = null;

        CheckHostResult(
            resultCode: ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(
                value: operation.HostReadback,
                index: HostMapResourceSlot))(
                operation.HostReadback,
                0,
                &range,
                &mapped),
            operation: "query readback map");

        if (mapped == null)
        {
            Environment.FailFast(message: "[graphics] Native query readback map returned null.");
        }

        try
        {
            // Same authority and lock order as the checked color readback path.
            lock (HostResourceGate)
            {
                lock (GpuWritableBackingGate)
                {
                    if (!IsResource(value: operation.Destination))
                    {
                        Environment.FailFast(message: "[graphics] Native query destination is no longer live.");
                    }

                    var destination = (ResourceObject*)operation.Destination;
                    var address = operation.Address + operation.Offset;

                    if (destination->Generation != operation.Generation
                        || destination->Address != operation.Address
                        || !IsOwnedReadbackTarget(
                            output: destination,
                            offset: operation.Offset,
                            bytes: operation.Bytes))
                    {
                        Environment.FailFast(
                            message: "[graphics] Native query destination identity changed.");
                    }

                    if (!TryAccessNativeQueryDestination(
                            address: address,
                            bytes: operation.Bytes,
                            source: (nint)mapped))
                    {
                        Environment.FailFast(
                            message: "[graphics] Native query publication authority refused.");
                    }

                    nuint written = 0;

                    if (WriteProcessMemory(
                            process: -1,
                            address: (void*)(nuint)address,
                            buffer: mapped,
                            size: (nuint)operation.Bytes,
                            transferred: &written)
                        == 0
                        || written != (nuint)operation.Bytes)
                    {
                        Environment.FailFast(message: "[graphics] Native query result publication failed.");
                    }
                }
            }
        }
        finally
        {
            var noWrites = default(HostRange);

            ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)Slot(
                value: operation.HostReadback,
                index: HostUnmapResourceSlot))(
                operation.HostReadback,
                0,
                &noWrites);
        }

        TraceGraphicsSuccess(message: $"[graphics] IRX-NATIVE-QUERY GPU COMPLETED: bytes={operation.Bytes}.");
    }

    private static bool TryAccessNativeQueryDestination(
        ulong address,
        ulong bytes,
        nint source = 0)
    {
        // Caller must hold GpuWritableBackingGate.
        if (_gpuWritableBackingHistoryIncomplete)
        {
            return false;
        }

        bool Access()
        {
            // Admission check only. No publication.
            if (source == 0)
            {
                return true;
            }

            nuint written = 0;

            return WriteProcessMemory(
                    process: -1,
                    address: (void*)(nuint)address,
                    buffer: (void*)source,
                    size: (nuint)bytes,
                    transferred: &written)
                != 0
                && written == (nuint)bytes;
        }

        if (!HasGpuWritableBackingOverlap(
                address: address,
                bytes: bytes))
        {
            return Access();
        }

        // Historical overlap is not necessarily an active GPU reservation.
        if (_textureReservationHistoryIncomplete
            || _captureMappedTextureBacking is not { } capture
            || !IsPrivateShaderInput(
                address: address,
                bytes: bytes))
        {
            return false;
        }

        var status = capture(
            address: address,
            bytes: bytes,
            expected: default(ImmutableArray<(ulong SectionId, ulong ByteOffset, ulong ByteLength)>),
            allowUntracked: false,
            read: () =>
                IsPrivateShaderInput(
                    address: address,
                    bytes: bytes)
                && DescriptorRange(
                    address: address,
                    size: bytes,
                    writable: true)
                && Access(),
            activeRanges: default(ReadOnlySpan<(ulong Address, ulong Bytes)>),
            allowRetiredPrivate: true);

        if (status != MappedTextureSnapshotStatus.CapturedRetiredPrivate)
        {
            Console.Error.WriteLine(
                value: $"[graphics] IRX-NATIVE-QUERY authority refused: "
                + $"status={status}; address=0x{address:X}; bytes={bytes}.");

            return false;
        }

        return true;
    }
}
