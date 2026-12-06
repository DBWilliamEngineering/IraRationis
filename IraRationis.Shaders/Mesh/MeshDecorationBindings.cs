// /*
//  * @file MeshDecorationBindings.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Mesh\MeshDecorationBindings.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 11-29-2026::14:11:51
//  */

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
