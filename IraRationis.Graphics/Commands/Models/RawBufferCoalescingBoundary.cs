// /*
//  * @file RawBufferCoalescingBoundary.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Commands\Models\RawBufferCoalescingBoundary.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-03-2026::21:12:57
//  */

/*
 * @file RawBufferCoalescingBoundary.cs
 * @description Retains the views and constant descriptor for deferred raw-buffer coalescing.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Graphics.Commands.Models;

internal sealed record RawBufferCoalescingBoundary(
    CpuBufferView Records,
    CpuBufferView Bins,
    ulong ConstantHandle,
    RawCoalescingBackingProof? Backing);
