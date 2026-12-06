// /*
//  * @file EntityMaskShaderPair.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Shaders\Models\EntityMaskShaderPair.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 11-29-2026::00:11:41
//  */

/*
 * @file EntityMaskShaderPair.cs
 * @description Owns the verified original shader containers for the EntityMask clear and depth-copy pass.
 * @author Damon William
 * @date 2026-11-29
 */

namespace IraRationis.Graphics.Shaders.Models;

internal sealed record EntityMaskShaderPair(
    byte[] Vertex,
    byte[] Pixel);
