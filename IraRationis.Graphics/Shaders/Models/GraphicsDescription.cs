// /*
//  * @file GraphicsDescription.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Shaders\Models\GraphicsDescription.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Shaders.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct GraphicsDescription
{
    public nint Root;

    public ShaderBytecode Vertex;

    public ShaderBytecode Pixel;

    public ShaderBytecode Domain;

    public ShaderBytecode Hull;

    public ShaderBytecode Geometry;
}
