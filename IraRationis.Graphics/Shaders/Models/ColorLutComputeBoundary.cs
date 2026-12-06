// /*
//  * @file ColorLutComputeBoundary.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Shaders\Models\ColorLutComputeBoundary.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.Shaders.Models;

internal sealed record ColorLutComputeBoundary(
    TextureSource Input,
    TextureSource Output,
    ulong Table,
    nint InputHost,
    nint OutputHost,
    nint Root,
    nint Pipeline,
    uint CurveFormat = 0,
    uint GroupsX = 0,
    int CurveBytes = 0);
