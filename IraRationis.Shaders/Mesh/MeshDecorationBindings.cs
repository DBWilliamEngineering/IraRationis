/*
 * @file MeshDecorationBindings.cs
 * @description Identifies the guest descriptors needed for two decoration layers.
 * @author Damon William
 * @date 2026-11-29
 */

namespace IraRationis.Shaders.Mesh;

public readonly record struct MeshDecorationBindings(
    uint FirstTextureIndex,
    uint SecondTextureIndex,
    uint SamplerIndex);
