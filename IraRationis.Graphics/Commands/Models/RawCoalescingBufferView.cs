/*
 * @file RawCoalescingBufferView.cs
 * @description Retains the resolved byte range and generation of a CPU-backed raw UAV.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Graphics.Commands.Models;

internal readonly record struct RawCoalescingBufferView(ulong Handle, ulong Token, nint Resource, long Generation,
    ulong Address, int Bytes);
