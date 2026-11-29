/*
 * @file TextureBackingEvent.cs
 * @description Captures a guest texture backing event without retaining the resource.
 * @author Damon William
 * @date 2026-11-28
 */

using IraRationis.Graphics.Resources.Models;

namespace IraRationis.Graphics.Diagnostics.Models;

internal readonly record struct TextureBackingEvent(
    string Operation,
    ulong Address,
    ulong Size,
    long Generation,
    ResourceDescription Description,
    nint WriterQueue,
    long Presents,
    TextureGuestCallSites GuestCallSites);
