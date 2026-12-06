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

    private static bool TryRecordHeapRelocation(nint list, RecordedCommandState state, ComputePipelineState pipeline,
        uint groupsX, uint groupsY, uint groupsZ, uint flags, IndirectDispatchSource? indirect = null)
    {
        if (_host == null || Host(list) == 0 || !IsBufferStoreCommandList(*(uint*)(list + 0x10)) || flags != 0 ||
            groupsX > HeapRelocationProgram.MaximumMoves || groupsY != 1 || groupsZ != 1 ||
            state.Compute.Signature != pipeline.Root || !IsRootSignature(pipeline.Root) ||
            state.Compute.Constants.Count != 0 || state.Compute.Views.Count != 0 ||
            state.MemoryBoundaries.Count >= MaximumMemoryOperations ||
            !state.Compute.Tables.TryGetValue(HeapRelocationProgram.TableSlot, out var table) ||
            Convert.ToHexString(SHA256.HashData(RootSignatureBlob(pipeline.Root))) != HeapRelocationProgram.RootHash)
        {
            return RejectColorLutDispatch("heap relocation dispatch or root layout");
        }

        HeapRelocationProgram program;

        try
        {
            program = HeapRelocationPlans.GetValue(pipeline.Shader, static shader =>
            {
                var programs = NativeProgramReader.Read(ShaderContainer.Parse(shader.Bytes));

                return programs is [var native] && HeapRelocationProgram.Translate(native) is { } translated
                    ? translated
                    : throw new InvalidDataException("native program or resource metadata differs");
            });
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            return RejectColorLutDispatch($"heap relocation program: {exception.Message}");
        }

        var bindings = program.Bindings;

        if (!TryRawCoalescingHandle(table, bindings.Heap, out var heapHandle) ||
            !TryRawCoalescingHandle(table, bindings.Bins, out var binHandle) ||
            !TryRawCoalescingHandle(table, bindings.Locations, out var locationHandle) ||
            !TryRawCoalescingHandle(table, bindings.Moves, out var moveHandle) ||
            !TryRawCoalescingHandle(table, bindings.Constants, out var constantHandle) ||
            !TryResolveRawCoalescingView(heapHandle, out var heap) ||
            !TryResolveRawCoalescingView(binHandle, out var bins) ||
            !TryResolveCpuBufferView(locationHandle, 0, ObservedCpuUavAdditionalFlag, out var locations) ||
            !TryResolveCpuBufferView(moveHandle, HeapRelocationProgram.MoveStride, 0, out var moves) ||
            !TryReadConstantDescriptor(constantHandle, HeapRelocationProgram.ConstantBytes, out var constants) ||
            constants.Size != HeapRelocationProgram.ConstantBytes
            || groupsX > moves.Bytes / HeapRelocationProgram.MoveStride)
        {
            return RejectColorLutDispatch("heap relocation UAV or CBV view contract");
        }

        ReadOnlySpan<CpuBufferView> views = [heap, bins, locations, moves];
        var backing = new RawCoalescingBackingProof?[HeapRelocationPairCount];

        if (!TryProveRelocationBacking(views, backing, false))
        {
            return RejectColorLutDispatch("heap relocation UAVs require disjoint CPU backing");
        }

        foreach (var view in views)
        {
            state.RetainObject(view.Resource);
        }

        if (indirect is { } source)
        {
            state.RetainObject(source.Resource);

            if (source.CountSource is { } count)
            {
                state.RetainObject(count.Resource);
            }
        }

        var operation = new HeapRelocationBoundary(program, heap, bins, locations, moves, constantHandle, groupsX,
            indirect, backing);
        SealMemoryBoundary(list, state, null, null, new DeferredCopy(0, 0, 0, HeapRelocation: operation));
        TraceGraphicsSuccess($"[graphics] IRX-HEAP-RELOCATION RECORDED: shader={pipeline.Hash}; " +
                             $"indirect={indirect.HasValue}; heapBytes={heap.Bytes}; moveBytes={moves.Bytes}.");

        return true;
    }

    private static bool TryProveRelocationBacking(ReadOnlySpan<CpuBufferView> views,
        Span<RawCoalescingBackingProof?> proofs, bool revalidate)
    {
        var pair = 0;

        for (var first = 0; first < views.Length; first++)
        {
            for (var second = first + 1; second < views.Length; second++, pair++)
            {
                if (!TryProveRawCoalescingBacking(views[first], views[second], out var current))
                {
                    return false;
                }

                if (revalidate)
                {
                    var expected = proofs[pair];

                    if (expected is null ? current is not null : current is null || !expected.Matches(current))
                    {
                        return false;
                    }
                }
                else
                {
                    proofs[pair] = current;
                }
            }
        }

        return true;
    }

    private static bool IsRelocationBackingCurrent(HeapRelocationBoundary operation)
    {
        if (!IsRawCoalescingViewCurrent(operation.Heap) || !IsRawCoalescingViewCurrent(operation.Bins) ||
            !TryResolveCpuBufferView(operation.Locations.Handle, 0, ObservedCpuUavAdditionalFlag, out var locations) ||
            locations != operation.Locations ||
            !TryResolveCpuBufferView(operation.Moves.Handle, HeapRelocationProgram.MoveStride, 0, out var moves) ||
            moves != operation.Moves)
        {
            return false;
        }

        ReadOnlySpan<CpuBufferView> views = [operation.Heap, operation.Bins, operation.Locations, moves];

        return TryProveRelocationBacking(views, operation.Backing, true);
    }

    private static void ExecuteHeapRelocation(nint queue, HeapRelocationBoundary operation)
    {
        var started = Stopwatch.GetTimestamp();

        if (queue == 0)
        {
            throw new InvalidOperationException("Heap relocation requires a live queue.");
        }

        // The argument/count packet has its own generation and CPU-authority checks.
        // A proven empty dispatch has no invocations and cannot access any UAV or CBV.
        var groupCount = ReadRelocationGroupCount(operation);

        if (groupCount == 0)
        {
            Interlocked.Increment(ref _dispatches);

            return;
        }

        if (groupCount > HeapRelocationProgram.MaximumMoves ||
            groupCount > operation.Moves.Bytes / HeapRelocationProgram.MoveStride ||
            !IsRelocationBackingCurrent(operation))
        {
            throw new InvalidOperationException($"Heap relocation dispatch or backing changed. Groups={groupCount}.");
        }

        PublishHeapRelocations(operation, (int)groupCount);

        Interlocked.Increment(ref _dispatches);
        TraceGraphicsSuccess($"[graphics] IRX-HEAP-RELOCATION COMPLETED: moves={groupCount}; " +
                             $"indirect={operation.Indirect.HasValue}; elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F3}.");
    }

    private static void PublishHeapRelocations(HeapRelocationBoundary operation, int groups)
    {
        var heapWordCount = operation.Heap.Bytes / sizeof(uint);
        var binWordCount = operation.Bins.Bytes / sizeof(uint);
        var locationWordCount = operation.Locations.Bytes / sizeof(uint);
        var moveWordCount = groups * (HeapRelocationProgram.MoveStride / sizeof(uint));
        var heapMaskCount = HeapRelocationProgram.WriteMaskCount(heapWordCount);
        var binMaskCount = HeapRelocationProgram.WriteMaskCount(binWordCount);
        var locationMaskCount = HeapRelocationProgram.WriteMaskCount(locationWordCount);
        var staging = ArrayPool<uint>.Shared.Rent(heapWordCount + binWordCount + locationWordCount + moveWordCount);
        ulong[]? writeMasks = null;

        try
        {
            writeMasks = ArrayPool<ulong>.Shared.Rent(heapMaskCount + binMaskCount + locationMaskCount);
            var heap = staging.AsSpan(0, heapWordCount);
            var bins = staging.AsSpan(heapWordCount, binWordCount);
            var locations = staging.AsSpan(heapWordCount + binWordCount, locationWordCount);
            var moves = staging.AsSpan(heapWordCount + binWordCount + locationWordCount, moveWordCount);
            var heapWrites = writeMasks.AsSpan(0, heapMaskCount);
            var binWrites = writeMasks.AsSpan(heapMaskCount, binMaskCount);
            var locationWrites = writeMasks.AsSpan(heapMaskCount + binMaskCount, locationMaskCount);
            Span<uint> constants = stackalloc uint[HeapRelocationProgram.ConstantBytes / sizeof(uint)];

            if (!TryReadConstantDescriptor(operation.ConstantHandle, HeapRelocationProgram.ConstantBytes,
                    out var constant) ||
                constant.Size != HeapRelocationProgram.ConstantBytes ||
                !TryReadGuestMemory(constant.Address, MemoryMarshal.AsBytes(constants)) ||
                !TryReadGuestMemory(operation.Heap.Address, MemoryMarshal.AsBytes(heap)) ||
                !TryReadGuestMemory(operation.Bins.Address, MemoryMarshal.AsBytes(bins)) ||
                !TryReadGuestMemory(operation.Moves.Address, MemoryMarshal.AsBytes(moves)) ||
                !TryReadConstantDescriptor(operation.ConstantHandle, HeapRelocationProgram.ConstantBytes,
                    out var current) ||
                !MatchesConstantDescriptor(constant, current))
            {
                throw new InvalidOperationException("Heap relocation live memory snapshot is unavailable.");
            }

            operation.Program.Execute(constants, moves, heap, bins, locations, heapWrites, binWrites, locationWrites);

            lock (HostResourceGate)
            {
                if (!IsRelocationBackingCurrent(operation))
                {
                    throw new InvalidOperationException("Heap relocation backing changed before publication.");
                }

                PublishCoalescedRecordRanges(operation.Heap.Address, heap, heapWrites);
                PublishCoalescedRecordRanges(operation.Bins.Address, bins, binWrites);
                PublishCoalescedRecordRanges(operation.Locations.Address, locations, locationWrites);
            }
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
