/*
 * @file HeapRelocationBoundary.cs
 * @description Retains the allocation relocation buffers and either direct or deferred dispatch dimensions.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Graphics.Commands.Models;

internal sealed record HeapRelocationBoundary(RawCoalescingBufferView Heap, RawCoalescingBufferView Bins,
    RawCoalescingBufferView Locations, RawCoalescingBufferView Moves, ulong ConstantHandle, uint DirectGroupCount,
    IndirectDispatchSource? Indirect, RawCoalescingBackingProof?[] Backing);
