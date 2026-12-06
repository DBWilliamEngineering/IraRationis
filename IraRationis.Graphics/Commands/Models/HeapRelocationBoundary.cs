// /*
//  * @file HeapRelocationBoundary.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Commands\Models\HeapRelocationBoundary.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-03-2026::22:12:35
//  */

/*
 * @file HeapRelocationBoundary.cs
 * @description Retains the allocation relocation buffers and either direct or deferred dispatch dimensions.
 * @author Damon William
 * @date 2026-12-03
 */

using IraRationis.Shaders.Compute;

namespace IraRationis.Graphics.Commands.Models;

internal sealed record HeapRelocationBoundary(
    HeapRelocationProgram Program,
    CpuBufferView Heap,
    CpuBufferView Bins,
    CpuBufferView Locations,
    CpuBufferView Moves,
    ulong ConstantHandle,
    uint DirectGroupCount,
    IndirectDispatchSource? Indirect,
    RawCoalescingBackingProof?[] Backing);
