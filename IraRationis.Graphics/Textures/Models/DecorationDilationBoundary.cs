// /*
//  * @file DecorationDilationBoundary.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\Models\DecorationDilationBoundary.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Textures.Models;

internal sealed record DecorationDilationBoundary(
    TextureSource Stencil,
    TextureSource Color,
    ulong ConstantHandle,
    uint GroupsX,
    uint GroupsY,
    uint GroupsZ,
    uint Mip,
    TextureTransferBackingProof? BackingProof);
