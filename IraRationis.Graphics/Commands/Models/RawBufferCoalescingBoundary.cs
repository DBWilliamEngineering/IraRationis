/*
 * @file RawBufferCoalescingBoundary.cs
 * @description Retains the views and constant descriptor for deferred raw-buffer coalescing.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Graphics.Commands.Models;

internal sealed record RawBufferCoalescingBoundary(RawCoalescingBufferView Records, RawCoalescingBufferView Bins,
    ulong ConstantHandle, RawCoalescingBackingProof? Backing);
