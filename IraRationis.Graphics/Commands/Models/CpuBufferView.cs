/*
 * @file CpuBufferView.cs
 * @description Retains the resolved range and generation of a CPU-backed buffer UAV.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Graphics.Commands.Models;

internal readonly record struct CpuBufferView(
    ulong Handle,
    ulong Token,
    nint Resource,
    long Generation,
    ulong Address,
    int Bytes);
