/*
 * @file HeapCompactionBoundary.cs
 * @description Retains the compiled workgroup and resolved UAVs for ordered heap compaction.
 * @author Damon William
 * @date 2026-12-03
 */

using IraRationis.Shaders.Compute;

namespace IraRationis.Graphics.Commands.Models;

internal sealed record HeapCompactionBoundary(
    HeapCompactionProgram Program,
    CpuBufferView Heap,
    CpuBufferView Status,
    CpuBufferView Moves,
    ulong ConstantHandle,
    HeapCompactionBacking Backing);
