// /*
//  * @file RasterExpression.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Raster\Models\RasterExpression.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Shaders.Raster.Models;

public enum RasterExpression
{
    Position,

    Color,

    TexCoord,

    Constant,

    Add,

    Subtract,

    Multiply,

    Saturate,

    Sample
}
