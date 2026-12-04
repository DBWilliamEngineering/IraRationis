/*
 * @file HeapCompactionBindings.cs
 * @description Names the native descriptor offsets consumed by the heap compaction workgroup.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Shaders.Compute.Models;

public readonly record struct HeapCompactionBindings(ulong Heap, ulong Status, ulong Moves, ulong Constants);
