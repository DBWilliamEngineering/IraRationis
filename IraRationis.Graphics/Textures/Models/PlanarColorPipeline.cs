// /*
//  * @file PlanarColorPipeline.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\Models\PlanarColorPipeline.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Textures.Models;

internal sealed record PlanarColorPipeline(
    nint Root,
    nint Pipeline,
    bool SrgbTexture);
