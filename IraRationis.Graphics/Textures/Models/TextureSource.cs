// /*
//  * @file TextureSource.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\Models\TextureSource.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Textures.Models;

internal sealed record TextureSource(
    ulong Handle,
    ulong Token,
    uint Kind,
    nint Resource,
    long Generation,
    byte[]? Description);
