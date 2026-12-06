// /*
//  * @file HeapRelocationBindings.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Models\HeapRelocationBindings.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-03-2026::22:12:49
//  */

/*
 * @file HeapRelocationBindings.cs
 * @description Identifies the native heap, free bins, allocation locations, move list and constant buffer.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Shaders.Compute.Models;

public readonly record struct HeapRelocationBindings(
    ulong Heap,
    ulong Bins,
    ulong Locations,
    ulong Moves,
    ulong Constants);
