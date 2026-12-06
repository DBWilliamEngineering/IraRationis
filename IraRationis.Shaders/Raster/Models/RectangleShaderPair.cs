// /*
//  * @file RectangleShaderPair.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Raster\Models\RectangleShaderPair.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Shaders.Raster.Models;

public sealed record RectangleShaderPair(
    string VertexSource,
    string GeometrySource,
    string PixelSource,
    uint Register,
    uint Space,
    bool IndexedArray = false,
    bool SamplesDualMasks = false)
{
    public int IndexedVertexConstantBytes
    {
        get;

        init;
    } = 64;
}
