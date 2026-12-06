// /*
//  * @file PlanarColorTextureBinding.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\Models\PlanarColorTextureBinding.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Textures.Models;

internal sealed record PlanarColorTextureBinding(
    TextureSource Source,
    nint Host,
    uint? DepthPlaneSubresource = null);
