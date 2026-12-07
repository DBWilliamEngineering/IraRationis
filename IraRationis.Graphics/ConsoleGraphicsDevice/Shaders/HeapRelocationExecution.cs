// /*
//  * @file HeapRelocationExecution.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\HeapRelocationExecution.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file HeapRelocationExecution.cs
 * @description Records and submits the captured heap relocation through direct and indirect compute dispatch.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int HeapRelocationViewCount = 4;

    private const int HeapRelocationPairCount = HeapRelocationViewCount * (HeapRelocationViewCount - 1) / 2;

    private static readonly ConditionalWeakTable<ComputeShaderContainer, HeapRelocationProgram> HeapRelocationPlans =
        new();

    private static bool TryRecordHeapRelocation(
        nint list,
        RecordedCommandState state,
        ComputePipelineState pipeline,
        uint groupsX,
        uint groupsY,
        uint groupsZ,
        uint flags,
        IndirectDispatchSource? indirect = null)
    {
        if (_host == null
            || Host(value: list) == 0
            || !IsBufferStoreCommandList(listType: *(uint*)(list + 0x10))
            || flags != 0
            || groupsX > HeapRelocationProgram.MaximumMoves
            || groupsY != 1
            || groupsZ != 1
            || state.Compute.Signature != pipeline.Root
            || !IsRootSignature(value: pipeline.Root)
            || state.Compute.Constants.Count != 0
            || state.Compute.Views.Count != 0
            || state.MemoryBoundaries.Count >= MaximumMemoryOperations
            || !state.Compute.Tables.TryGetValue(
                key: HeapRelocationProgram.TableSlot,
                value: out var table)
            || Convert.ToHexString(inArray: SHA256.HashData(source: RootSignatureBlob(value: pipeline.Root)))
            != HeapRelocationProgram.RootHash)
        {
            return RejectColorLutDispatch(reason: "heap relocation dispatch or root layout");
        }

        HeapRelocationProgram program;

        try
        {
            program = HeapRelocationPlans.GetValue(
                key: pipeline.Shader,
                createValueCallback: static shader =>
                {
                    var programs = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: shader.Bytes));

                    return programs is [var native]
                        && HeapRelocationProgram.Translate(program: native) is { } translated
                            ? translated
                            : throw new InvalidDataException(message: "native program or resource metadata differs");
                });
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            return RejectColorLutDispatch(reason: $"heap relocation program: {exception.Message}");
        }

        var bindings = program.Bindings;

        if (!TryRawCoalescingHandle(
                table: table,
                offset: bindings.Heap,
                handle: out var heapHandle)
            || !TryRawCoalescingHandle(
                table: table,
                offset: bindings.Bins,
                handle: out var binHandle)
            || !TryRawCoalescingHandle(
                table: table,
                offset: bindings.Locations,
                handle: out var locationHandle)
            || !TryRawCoalescingHandle(
                table: table,
                offset: bindings.Moves,
                handle: out var moveHandle)
            || !TryRawCoalescingHandle(
                table: table,
                offset: bindings.Constants,
                handle: out var constantHandle)
            || !TryResolveRawCoalescingView(
                handle: heapHandle,
                view: out var heap)
            || !TryResolveRawCoalescingView(
                handle: binHandle,
                view: out var bins)
            || !TryResolveCpuBufferView(
                handle: locationHandle,
                structureStride: 0,
                allowedAdditionalFlags: ObservedCpuUavAdditionalFlag,
                view: out var locations)
            || !TryResolveCpuBufferView(
                handle: moveHandle,
                structureStride: HeapRelocationProgram.MoveStride,
                allowedAdditionalFlags: 0,
                view: out var moves)
            || !TryReadConstantDescriptor(
                address: constantHandle,
                minimum: HeapRelocationProgram.ConstantBytes,
                descriptor: out var constants)
            || constants.Size != HeapRelocationProgram.ConstantBytes
            || groupsX > moves.Bytes / HeapRelocationProgram.MoveStride)
        {
            return RejectColorLutDispatch(reason: "heap relocation UAV or CBV view contract");
        }

        ReadOnlySpan<CpuBufferView> views = [heap, bins, locations, moves];
        var backing = new RawCoalescingBackingProof?[HeapRelocationPairCount];

        if (!TryProveRelocationBacking(
                views: views,
                proofs: backing,
                revalidate: false))
        {
            return RejectColorLutDispatch(reason: "heap relocation UAVs require disjoint CPU backing");
        }

        foreach (var view in views)
        {
            state.RetainObject(value: view.Resource);
        }

        if (indirect is { } source)
        {
            state.RetainObject(value: source.Resource);

            if (source.CountSource is { } count)
            {
                state.RetainObject(value: count.Resource);
            }
        }

        var operation = new HeapRelocationBoundary(
            Program: program,
            Heap: heap,
            Bins: bins,
            Locations: locations,
            Moves: moves,
            ConstantHandle: constantHandle,
            DirectGroupCount: groupsX,
            Indirect: indirect,
            Backing: backing);

        SealMemoryBoundary(
            self: list,
            state: state,
            write: null,
            wait: null,
            copy: new DeferredCopy(
                Destination: 0,
                Source: 0,
                Size: 0,
                HeapRelocation: operation));

        TraceGraphicsSuccess(
            message: $"[graphics] IRX-HEAP-RELOCATION RECORDED: shader={pipeline.Hash}; "
            + $"indirect={indirect.HasValue}; heapBytes={heap.Bytes}; moveBytes={moves.Bytes}.");

        return true;
    }

    private static bool TryProveRelocationBacking(
        ReadOnlySpan<CpuBufferView> views,
        Span<RawCoalescingBackingProof?> proofs,
        bool revalidate)
    {
        var pair = 0;

        for (var first = 0; first < views.Length; first++)
        {
            for (var second = first + 1; second < views.Length; second++, pair++)
            {
                if (!TryProveRawCoalescingBacking(
                        records: views[index: first],
                        bins: views[index: second],
                        proof: out var current))
                {
                    return false;
                }

                if (revalidate)
                {
                    var expected = proofs[index: pair];

                    if (expected is null
                            ? current is not null
                            : current is null || !expected.Matches(other: current))
                    {
                        return false;
                    }
                }
                else
                {
                    proofs[index: pair] = current;
                }
            }
        }

        return true;
    }

    private static bool IsRelocationBackingCurrent(
        HeapRelocationBoundary operation)
    {
        if (!IsRawCoalescingViewCurrent(retained: operation.Heap)
            || !IsRawCoalescingViewCurrent(retained: operation.Bins)
            || !TryResolveCpuBufferView(
                handle: operation.Locations.Handle,
                structureStride: 0,
                allowedAdditionalFlags: ObservedCpuUavAdditionalFlag,
                view: out var locations)
            || locations != operation.Locations
            || !TryResolveCpuBufferView(
                handle: operation.Moves.Handle,
                structureStride: HeapRelocationProgram.MoveStride,
                allowedAdditionalFlags: 0,
                view: out var moves)
            || moves != operation.Moves)
        {
            return false;
        }

        ReadOnlySpan<CpuBufferView> views = [operation.Heap, operation.Bins, operation.Locations, moves];

        return TryProveRelocationBacking(
            views: views,
            proofs: operation.Backing,
            revalidate: true);
    }

    private static void ExecuteHeapRelocation(
        nint queue,
        HeapRelocationBoundary operation)
    {
        var started = Stopwatch.GetTimestamp();

        if (queue == 0)
        {
            throw new InvalidOperationException(message: "Heap relocation requires a live queue.");
        }

        if (operation.Indirect is { MaximumCount: > 1 } batch)
        {
            // Snapshot once. Revalidate all packet geometry before publishing any move.
            lock (HostResourceGate)
            {
                var packets = ReadIndirectDispatchBatch(source: batch);

                for (var index = 0; index < packets.Length; index += 3)
                {
                    var dimensions = packets.AsSpan(
                        start: index,
                        length: 3);

                    if (!dimensions.Contains(value: 0U)
                        && (dimensions[index: 1] != 1
                            || dimensions[index: 2] != 1
                            || dimensions[index: 0] > HeapRelocationProgram.MaximumMoves
                            || dimensions[index: 0] > operation.Moves.Bytes / HeapRelocationProgram.MoveStride))
                    {
                        throw new InvalidOperationException(
                            message: "Indirect relocation batch geometry exceeds its proved view.");
                    }
                }

                for (var index = 0; index < packets.Length; index += 3)
                {
                    var dimensions = packets.AsSpan(
                        start: index,
                        length: 3);

                    if (!dimensions.Contains(value: 0U))
                    {
                        ExecuteHeapRelocation(
                            queue: queue,
                            operation: operation with
                            {
                                Indirect = null,
                                DirectGroupCount = dimensions[index: 0]
                            });
                    }
                }
            }

            return;
        }

        // The argument/count packet has its own generation and CPU-authority checks.
        // A proven empty dispatch has no invocations and cannot access any UAV or CBV.
        var groupCount = ReadRelocationGroupCount(operation: operation);

        if (groupCount == 0)
        {
            Interlocked.Increment(location: ref _dispatches);

            return;
        }

        if (groupCount > HeapRelocationProgram.MaximumMoves
            || groupCount > operation.Moves.Bytes / HeapRelocationProgram.MoveStride
            || !IsRelocationBackingCurrent(operation: operation))
        {
            throw new InvalidOperationException(
                message: $"Heap relocation dispatch or backing changed. Groups={groupCount}.");
        }

        PublishHeapRelocations(
            operation: operation,
            groups: (int)groupCount);

        Interlocked.Increment(location: ref _dispatches);

        TraceGraphicsSuccess(
            message: $"[graphics] IRX-HEAP-RELOCATION COMPLETED: moves={groupCount}; "
            + $"indirect={operation.Indirect.HasValue}; elapsedMs={Stopwatch.GetElapsedTime(startingTimestamp: started).TotalMilliseconds:F3}.");
    }

    private static void PublishHeapRelocations(
        HeapRelocationBoundary operation,
        int groups)
    {
        var heapWordCount = operation.Heap.Bytes / sizeof(uint);
        var binWordCount = operation.Bins.Bytes / sizeof(uint);
        var locationWordCount = operation.Locations.Bytes / sizeof(uint);
        var moveWordCount = groups * (HeapRelocationProgram.MoveStride / sizeof(uint));
        var heapMaskCount = HeapRelocationProgram.WriteMaskCount(words: heapWordCount);
        var binMaskCount = HeapRelocationProgram.WriteMaskCount(words: binWordCount);
        var locationMaskCount = HeapRelocationProgram.WriteMaskCount(words: locationWordCount);

        var staging = ArrayPool<uint>.Shared.Rent(
            minimumLength: heapWordCount + binWordCount + locationWordCount + moveWordCount);

        ulong[]? writeMasks = null;

        try
        {
            writeMasks = ArrayPool<ulong>.Shared.Rent(minimumLength: heapMaskCount + binMaskCount + locationMaskCount);

            var heap = staging.AsSpan(
                start: 0,
                length: heapWordCount);

            var bins = staging.AsSpan(
                start: heapWordCount,
                length: binWordCount);

            var locations = staging.AsSpan(
                start: heapWordCount + binWordCount,
                length: locationWordCount);

            var moves = staging.AsSpan(
                start: heapWordCount + binWordCount + locationWordCount,
                length: moveWordCount);

            var heapWrites = writeMasks.AsSpan(
                start: 0,
                length: heapMaskCount);

            var binWrites = writeMasks.AsSpan(
                start: heapMaskCount,
                length: binMaskCount);

            var locationWrites = writeMasks.AsSpan(
                start: heapMaskCount + binMaskCount,
                length: locationMaskCount);

            Span<uint> constants = stackalloc uint[HeapRelocationProgram.ConstantBytes / sizeof(uint)];

            if (!TryReadConstantDescriptor(
                    address: operation.ConstantHandle,
                    minimum: HeapRelocationProgram.ConstantBytes,
                    descriptor: out var constant)
                || constant.Size != HeapRelocationProgram.ConstantBytes
                || !TryReadGuestMemory(
                    address: constant.Address,
                    destination: MemoryMarshal.AsBytes(span: constants))
                || !TryReadGuestMemory(
                    address: operation.Heap.Address,
                    destination: MemoryMarshal.AsBytes(span: heap))
                || !TryReadGuestMemory(
                    address: operation.Bins.Address,
                    destination: MemoryMarshal.AsBytes(span: bins))
                || !TryReadGuestMemory(
                    address: operation.Moves.Address,
                    destination: MemoryMarshal.AsBytes(span: moves))
                || !TryReadConstantDescriptor(
                    address: operation.ConstantHandle,
                    minimum: HeapRelocationProgram.ConstantBytes,
                    descriptor: out var current)
                || !MatchesConstantDescriptor(
                    leftDescriptor: constant,
                    rightDescriptor: current))
            {
                throw new InvalidOperationException(message: "Heap relocation live memory snapshot is unavailable.");
            }

            operation.Program.Execute(
                constants: constants,
                moves: moves,
                heap: heap,
                bins: bins,
                locations: locations,
                heapWrites: heapWrites,
                binWrites: binWrites,
                locationWrites: locationWrites);

            lock (HostResourceGate)
            {
                if (!IsRelocationBackingCurrent(operation: operation))
                {
                    throw new InvalidOperationException(message: "Heap relocation backing changed before publication.");
                }

                PublishCoalescedRecordRanges(
                    view: operation.Heap,
                    words: heap,
                    writes: heapWrites);

                PublishCoalescedRecordRanges(
                    view: operation.Bins,
                    words: bins,
                    writes: binWrites);

                PublishCoalescedRecordRanges(
                    view: operation.Locations,
                    words: locations,
                    writes: locationWrites);
            }
        }
        finally
        {
            if (writeMasks is not null)
            {
                ArrayPool<ulong>.Shared.Return(array: writeMasks);
            }

            ArrayPool<uint>.Shared.Return(array: staging);
        }
    }
}
