/*
 * @file ColorPassAttachment.cs
 * @description A host RTV paired with the exact guest texture subresource it selects.
 * @author Damon William
 * @date 2026-11-29
 */

namespace IraRationis.Graphics.Drawing.Models;

internal readonly record struct ColorPassAttachment(
    nint Resource,
    nint Host,
    nuint Descriptor,
    uint Subresource,
    bool CoversResource,
    long ResourceGeneration = 0);
