/*
 * @file MeshStencilBindings.cs
 * @description Specifies the guest ranges consumed by the captured stencil mesh pipeline.
 * @author Damon William
 * @date 2026-11-29
 */

namespace IraRationis.Graphics.Drawing.Models;

internal readonly record struct MeshStencilBindings(
    MeshGuestBuffer Materials,
    MeshGuestBuffer Geometry,
    ulong ConstantsAddress);
