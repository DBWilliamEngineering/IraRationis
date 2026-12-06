// /*
//  * @file RasterNode.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Raster\Models\RasterNode.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Numerics;

namespace IraRationis.Shaders.Raster.Models;

public readonly record struct RasterNode(
    RasterExpression Operation,
    int Left = 0,
    int Right = 0,
    Vector4 Constant = default);
