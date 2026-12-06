// /*
//  * @file RasterVertex.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\RasterVertex.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Numerics;
using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Drawing.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
public readonly struct RasterVertex
{
    public readonly Vector4 Position, Color, TexCoord;

    public RasterVertex(
        Vector4 position,
        Vector4 color,
        Vector4 texCoord)
    {
        Position = position;
        Color = color;
        TexCoord = texCoord;
    }
}
