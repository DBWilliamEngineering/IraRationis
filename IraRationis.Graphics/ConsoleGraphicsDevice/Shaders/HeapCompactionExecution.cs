// /*
//  * @file HeapCompactionExecution.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\HeapCompactionExecution.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file HeapCompactionExecution.cs
 * @description Resolves CPU-backed heap compaction buffers and publishes workgroup stores in guest queue order.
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
using IraRationis.Shaders.Compute.Models;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    // Both captured allocator UAVs carrying this console resource bit resolve to private or mapped CPU backing.
    private const uint ObservedCpuUavAdditionalFlag = 0x20000;

    private const int WriteMaskWordBits = sizeof(ulong) * 8;

    private static readonly ConditionalWeakTable<ComputeShaderContainer, HeapCompactionProgram> HeapCompactionPlans =
        new();

    private static bool TryRecordHeapCompaction(
        nint list,
        RecordedCommandState state,
        ComputePipelineState pipeline,
        uint groupsX,
        uint groupsY,
        uint groupsZ,
        uint flags)
    {
        if (_host == null
            || Host(value: list) == 0
            || !IsBufferStoreCommandList(listType: *(uint*)(list + 0x10))
            || flags != 0
            || groupsX != 1
            || groupsY != 1
            || groupsZ != 1
            || state.Compute.Signature != pipeline.Root
            || !IsRootSignature(value: pipeline.Root)
            || state.Compute.Constants.Count != 0
            || state.Compute.Views.Count != 0
            || state.MemoryBoundaries.Count >= MaximumMemoryOperations
            || !state.Compute.Tables.TryGetValue(
                key: HeapCompactionProgram.TableSlot,
                value: out var table)
            || Convert.ToHexString(inArray: SHA256.HashData(source: RootSignatureBlob(value: pipeline.Root)))
            != HeapCompactionProgram.RootHash)
        {
            return RejectColorLutDispatch(reason: "heap compaction dispatch or root layout");
        }

        HeapCompactionProgram program;

        try
        {
            program = HeapCompactionPlans.GetValue(
                key: pipeline.Shader,
                createValueCallback: static shader =>
                {
                    var programs = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: shader.Bytes));

                    return programs is [var native]
                        && HeapCompactionProgram.Translate(program: native) is { } translated
                            ? translated
                            : throw new InvalidDataException(message: "native program or resource metadata differs");
                });
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            return RejectColorLutDispatch(reason: $"heap compaction program: {exception.Message}");
        }

        var bindings = program.Bindings;

        if (!TryRawCoalescingHandle(
                table: table,
                offset: bindings.Heap,
                handle: out var heapHandle)
            || !TryRawCoalescingHandle(
                table: table,
                offset: bindings.Status,
                handle: out var statusHandle)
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
            || !TryResolveCpuBufferView(
                handle: statusHandle,
                structureStride: 0,
                allowedAdditionalFlags: ObservedCpuUavAdditionalFlag,
                view: out var status)
            || status.Bytes < HeapCompactionProgram.StatusBytesWritten
            || !TryResolveCpuBufferView(
                handle: moveHandle,
                structureStride: HeapCompactionProgram.MoveStride,
                allowedAdditionalFlags: 0,
                view: out var moves)
            || !TryReadConstantDescriptor(
                address: constantHandle,
                minimum: HeapCompactionProgram.ConstantBytes,
                descriptor: out var constants)
            || constants.Size != HeapCompactionProgram.ConstantBytes)
        {
            return RejectColorLutDispatch(reason: "heap compaction UAV or CBV view contract");
        }

        if (!TryProveCompactionBacking(
                heap: heap,
                status: status,
                moves: moves,
                backing: out var backing))
        {
            return RejectColorLutDispatch(reason: "heap compaction UAVs require disjoint writable CPU backing");
        }

        state.RetainObject(value: heap.Resource);
        state.RetainObject(value: status.Resource);
        state.RetainObject(value: moves.Resource);

        var operation = new HeapCompactionBoundary(
            Program: program,
            Heap: heap,
            Status: status,
            Moves: moves,
            ConstantHandle: constantHandle,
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
                HeapCompaction: operation));

        TraceGraphicsSuccess(
            message: $"[graphics] IRX-HEAP-COMPACTION RECORDED: shader={pipeline.Hash}; heapBytes={heap.Bytes}; "
            + $"statusBytes={status.Bytes}; moveBytes={moves.Bytes}.");

        return true;
    }

    private static bool TryProveCompactionBacking(
        in CpuBufferView heap,
        in CpuBufferView status,
        in CpuBufferView moves,
        out HeapCompactionBacking backing)
    {
        backing = default(HeapCompactionBacking);

        if (!TryProveRawCoalescingBacking(
                records: heap,
                bins: status,
                proof: out var heapStatus)
            || !TryProveRawCoalescingBacking(
                records: heap,
                bins: moves,
                proof: out var heapMoves)
            || !TryProveRawCoalescingBacking(
                records: status,
                bins: moves,
                proof: out var statusMoves))
        {
            return false;
        }

        backing = new HeapCompactionBacking(
            HeapStatus: heapStatus,
            HeapMoves: heapMoves,
            StatusMoves: statusMoves);

        return true;
    }

    private static bool IsCompactionBackingCurrent(
        HeapCompactionBoundary operation)
    {
        return IsRawCoalescingViewCurrent(retained: operation.Heap)
            && TryResolveCpuBufferView(
                handle: operation.Status.Handle,
                structureStride: 0,
                allowedAdditionalFlags: ObservedCpuUavAdditionalFlag,
                view: out var status)
            && status == operation.Status
            && TryResolveCpuBufferView(
                handle: operation.Moves.Handle,
                structureStride: HeapCompactionProgram.MoveStride,
                allowedAdditionalFlags: 0,
                view: out var moves)
            && moves == operation.Moves
            && TryProveCompactionBacking(
                heap: operation.Heap,
                status: status,
                moves: moves,
                backing: out var backing)
            && operation.Backing.Matches(other: backing);
    }

    private static void ExecuteHeapCompaction(
        nint queue,
        HeapCompactionBoundary operation)
    {
        var started = Stopwatch.GetTimestamp();

        if (queue == 0
            || !IsCompactionBackingCurrent(operation: operation)
            || !TryReadConstantDescriptor(
                address: operation.ConstantHandle,
                minimum: HeapCompactionProgram.ConstantBytes,
                descriptor: out var constants)
            || constants.Size != HeapCompactionProgram.ConstantBytes)
        {
            throw new InvalidOperationException(
                message: "Heap compaction bindings or backing changed before submission.");
        }

        var heap = operation.Heap;
        var status = operation.Status;
        var moves = operation.Moves;

        var layout = new HeapCompactionStaging(
            HeapWords: heap.Bytes / sizeof(uint),
            StatusWords: status.Bytes / sizeof(uint),
            MoveWords: moves.Bytes / sizeof(uint));

        var staging = ArrayPool<uint>.Shared.Rent(minimumLength: layout.WordCount);
        ulong[]? writeMasks = null;

        try
        {
            writeMasks = ArrayPool<ulong>.Shared.Rent(minimumLength: layout.WriteMaskCount);

            var words = staging.AsSpan(
                start: 0,
                length: layout.WordCount);

            var masks = writeMasks.AsSpan(
                start: 0,
                length: layout.WriteMaskCount);

            var heapWords = words[..layout.HeapWords];

            var statusWords = words.Slice(
                start: layout.StatusStart,
                length: layout.StatusWords);

            var moveWords = words.Slice(
                start: layout.MoveStart,
                length: layout.MoveWords);

            var constantBytes = MemoryMarshal.AsBytes(span: words[layout.ConstantStart..]);

            if (!TryReadGuestMemory(
                    address: heap.Address,
                    destination: MemoryMarshal.AsBytes(span: heapWords))
                || !TryReadGuestMemory(
                    address: status.Address,
                    destination: MemoryMarshal.AsBytes(span: statusWords))
                || !TryReadGuestMemory(
                    address: moves.Address,
                    destination: MemoryMarshal.AsBytes(span: moveWords))
                || !TryReadGuestMemory(
                    address: constants.Address,
                    destination: constantBytes)
                || !TryReadConstantDescriptor(
                    address: operation.ConstantHandle,
                    minimum: constantBytes.Length,
                    descriptor: out var currentConstants)
                || !MatchesConstantDescriptor(
                    leftDescriptor: constants,
                    rightDescriptor: currentConstants))
            {
                throw new InvalidOperationException(message: "Heap compaction live memory snapshot is unavailable.");
            }

            operation.Program.Execute(
                staging: layout,
                words: words,
                writes: masks);

            lock (HostResourceGate)
            {
                if (!IsCompactionBackingCurrent(operation: operation))
                {
                    throw new InvalidOperationException(
                        message: "Heap compaction backing changed before write publication.");
                }

                PublishCoalescedRecordRanges(
                    address: heap.Address,
                    words: heapWords,
                    writes: masks[..(layout.StatusStart / WriteMaskWordBits)]);

                PublishCoalescedRecordRanges(
                    address: status.Address,
                    words: statusWords,
                    writes: masks[(layout.StatusStart / WriteMaskWordBits)..(layout.MoveStart / WriteMaskWordBits)]);

                PublishCoalescedRecordRanges(
                    address: moves.Address,
                    words: moveWords,
                    writes: masks[(layout.MoveStart / WriteMaskWordBits)..]);
            }

            Interlocked.Increment(location: ref _dispatches);

            TraceGraphicsSuccess(
                message: $"[graphics] IRX-HEAP-COMPACTION COMPLETED: moves={statusWords[index: 0]}; "
                + $"elapsedMs={Stopwatch.GetElapsedTime(startingTimestamp: started).TotalMilliseconds:F3}.");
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
