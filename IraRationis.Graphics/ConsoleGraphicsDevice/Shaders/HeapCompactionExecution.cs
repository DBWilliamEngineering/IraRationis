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

    private static bool TryRecordHeapCompaction(nint list, RecordedCommandState state, ComputePipelineState pipeline,
        uint groupsX, uint groupsY, uint groupsZ, uint flags)
    {
        if (_host == null || Host(list) == 0 || !IsBufferStoreCommandList(*(uint*)(list + 0x10)) || flags != 0 ||
            groupsX != 1 || groupsY != 1 || groupsZ != 1 || state.Compute.Signature != pipeline.Root ||
            !IsRootSignature(pipeline.Root) || state.Compute.Constants.Count != 0 || state.Compute.Views.Count != 0 ||
            state.MemoryBoundaries.Count >= MaximumMemoryOperations ||
            !state.Compute.Tables.TryGetValue(HeapCompactionProgram.TableSlot, out var table) ||
            Convert.ToHexString(SHA256.HashData(RootSignatureBlob(pipeline.Root))) != HeapCompactionProgram.RootHash)
        {
            return RejectColorLutDispatch("heap compaction dispatch or root layout");
        }

        HeapCompactionProgram program;

        try
        {
            program = HeapCompactionPlans.GetValue(pipeline.Shader, static shader =>
            {
                var programs = NativeProgramReader.Read(ShaderContainer.Parse(shader.Bytes));

                return programs is [var native] && HeapCompactionProgram.Translate(native) is { } translated
                    ? translated
                    : throw new InvalidDataException("native program or resource metadata differs");
            });
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            return RejectColorLutDispatch($"heap compaction program: {exception.Message}");
        }

        var bindings = program.Bindings;

        if (!TryRawCoalescingHandle(table, bindings.Heap, out var heapHandle) ||
            !TryRawCoalescingHandle(table, bindings.Status, out var statusHandle) ||
            !TryRawCoalescingHandle(table, bindings.Moves, out var moveHandle) ||
            !TryRawCoalescingHandle(table, bindings.Constants, out var constantHandle) ||
            !TryResolveRawCoalescingView(heapHandle, out var heap) ||
            !TryResolveCpuBufferView(statusHandle, 0, ObservedCpuUavAdditionalFlag, out var status) ||
            status.Bytes < HeapCompactionProgram.StatusBytesWritten ||
            !TryResolveCpuBufferView(moveHandle, HeapCompactionProgram.MoveStride, 0, out var moves) ||
            !TryReadConstantDescriptor(constantHandle, HeapCompactionProgram.ConstantBytes, out var constants) ||
            constants.Size != HeapCompactionProgram.ConstantBytes)
        {
            return RejectColorLutDispatch("heap compaction UAV or CBV view contract");
        }

        if (!TryProveCompactionBacking(heap, status, moves, out var backing))
        {
            return RejectColorLutDispatch("heap compaction UAVs require disjoint writable CPU backing");
        }

        state.RetainObject(heap.Resource);
        state.RetainObject(status.Resource);
        state.RetainObject(moves.Resource);

        var operation = new HeapCompactionBoundary(program, heap, status, moves, constantHandle, backing);
        SealMemoryBoundary(list, state, null, null, new DeferredCopy(0, 0, 0, HeapCompaction: operation));
        TraceGraphicsSuccess(
            $"[graphics] IRX-HEAP-COMPACTION RECORDED: shader={pipeline.Hash}; heapBytes={heap.Bytes}; " +
            $"statusBytes={status.Bytes}; moveBytes={moves.Bytes}.");

        return true;
    }

    private static bool TryProveCompactionBacking(in CpuBufferView heap, in CpuBufferView status,
        in CpuBufferView moves, out HeapCompactionBacking backing)
    {
        backing = default;

        if (!TryProveRawCoalescingBacking(heap, status, out var heapStatus) ||
            !TryProveRawCoalescingBacking(heap, moves, out var heapMoves) ||
            !TryProveRawCoalescingBacking(status, moves, out var statusMoves))
        {
            return false;
        }

        backing = new HeapCompactionBacking(heapStatus, heapMoves, statusMoves);

        return true;
    }

    private static bool IsCompactionBackingCurrent(HeapCompactionBoundary operation)
    {
        return IsRawCoalescingViewCurrent(operation.Heap) &&
               TryResolveCpuBufferView(operation.Status.Handle, 0, ObservedCpuUavAdditionalFlag, out var status) &&
               status == operation.Status &&
               TryResolveCpuBufferView(operation.Moves.Handle, HeapCompactionProgram.MoveStride, 0, out var moves) &&
               moves == operation.Moves &&
               TryProveCompactionBacking(operation.Heap, status, moves, out var backing)
               && operation.Backing.Matches(backing);
    }

    private static void ExecuteHeapCompaction(nint queue, HeapCompactionBoundary operation)
    {
        var started = Stopwatch.GetTimestamp();

        if (queue == 0 || !IsCompactionBackingCurrent(operation) ||
            !TryReadConstantDescriptor(operation.ConstantHandle, HeapCompactionProgram.ConstantBytes, out var constants)
            ||
            constants.Size != HeapCompactionProgram.ConstantBytes)
        {
            throw new InvalidOperationException("Heap compaction bindings or backing changed before submission.");
        }

        var heap = operation.Heap;
        var status = operation.Status;
        var moves = operation.Moves;
        var layout = new HeapCompactionStaging(heap.Bytes / sizeof(uint), status.Bytes / sizeof(uint),
            moves.Bytes / sizeof(uint));
        var staging = ArrayPool<uint>.Shared.Rent(layout.WordCount);
        ulong[]? writeMasks = null;

        try
        {
            writeMasks = ArrayPool<ulong>.Shared.Rent(layout.WriteMaskCount);
            var words = staging.AsSpan(0, layout.WordCount);
            var masks = writeMasks.AsSpan(0, layout.WriteMaskCount);
            var heapWords = words[..layout.HeapWords];
            var statusWords = words.Slice(layout.StatusStart, layout.StatusWords);
            var moveWords = words.Slice(layout.MoveStart, layout.MoveWords);
            var constantBytes = MemoryMarshal.AsBytes(words[layout.ConstantStart..]);

            if (!TryReadGuestMemory(heap.Address, MemoryMarshal.AsBytes(heapWords)) ||
                !TryReadGuestMemory(status.Address, MemoryMarshal.AsBytes(statusWords)) ||
                !TryReadGuestMemory(moves.Address, MemoryMarshal.AsBytes(moveWords)) ||
                !TryReadGuestMemory(constants.Address, constantBytes) ||
                !TryReadConstantDescriptor(operation.ConstantHandle, constantBytes.Length, out var currentConstants) ||
                !MatchesConstantDescriptor(constants, currentConstants))
            {
                throw new InvalidOperationException("Heap compaction live memory snapshot is unavailable.");
            }

            operation.Program.Execute(layout, words, masks);

            lock (HostResourceGate)
            {
                if (!IsCompactionBackingCurrent(operation))
                {
                    throw new InvalidOperationException("Heap compaction backing changed before write publication.");
                }

                PublishCoalescedRecordRanges(heap.Address, heapWords,
                    masks[..(layout.StatusStart / WriteMaskWordBits)]);
                PublishCoalescedRecordRanges(status.Address, statusWords,
                    masks[(layout.StatusStart / WriteMaskWordBits)..(layout.MoveStart / WriteMaskWordBits)]);
                PublishCoalescedRecordRanges(moves.Address, moveWords, masks[(layout.MoveStart / WriteMaskWordBits)..]);
            }

            Interlocked.Increment(ref _dispatches);
            TraceGraphicsSuccess($"[graphics] IRX-HEAP-COMPACTION COMPLETED: moves={statusWords[0]}; " +
                                 $"elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F3}.");
        }
        finally
        {
            if (writeMasks is not null)
            {
                ArrayPool<ulong>.Shared.Return(writeMasks);
            }

            ArrayPool<uint>.Shared.Return(staging);
        }
    }
}
