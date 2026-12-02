/*
 * @file MeshStencilPreparation.cs
 * @description Describes the retained attachment and upload layout for a mesh stencil dispatch.
 * @author Damon William
 * @date 2026-11-29
 */

using IraRationis.Shaders.Mesh;

namespace IraRationis.Graphics.Drawing.Models;

internal sealed record MeshStencilPreparation(
    nint TargetResource,
    long TargetGeneration,
    nint TargetHost,
    nint Upload,
    ulong Table,
    ulong RootAddress,
    uint Groups,
    MeshStencilUploadLayout Layout,
    MeshNativeBindingPlan NativeBindings,
    ColorPassAttachment[]? ColorTargets = null);
