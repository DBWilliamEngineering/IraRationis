// /*
//  * @file TextureLayout.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\TextureLayout.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.Textures;

internal sealed record TextureLayout(
    ResourceDescription Description,
    TexturePlane[] Planes,
    ulong Size,
    ulong Alignment);
