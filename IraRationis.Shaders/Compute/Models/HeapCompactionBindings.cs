// /*
//  * @file HeapCompactionBindings.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Models\HeapCompactionBindings.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-03-2026::22:12:20
//  */

/*
 * @file HeapCompactionBindings.cs
 * @description Names the native descriptor offsets consumed by the heap compaction workgroup.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Shaders.Compute.Models;

public readonly record struct HeapCompactionBindings(
    ulong Heap,
    ulong Status,
    ulong Moves,
    ulong Constants);
