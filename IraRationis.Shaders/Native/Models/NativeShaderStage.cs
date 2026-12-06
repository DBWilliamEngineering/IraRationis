// /*
//  * @file NativeShaderStage.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Native\Models\NativeShaderStage.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Shaders.Native.Models;

public enum NativeShaderStage
{
    Local,

    Hull,

    Export,

    Geometry,

    Vertex,

    Pixel,

    Mesh,

    Compute
}
