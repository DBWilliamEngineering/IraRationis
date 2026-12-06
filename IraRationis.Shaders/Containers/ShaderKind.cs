// /*
//  * @file ShaderKind.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Containers\ShaderKind.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Shaders.Containers;

public enum ShaderKind : ushort
{
    Pixel,

    Vertex,

    Geometry,

    Hull,

    Domain,

    Compute,

    Library,

    RayGeneration,

    Intersection,

    AnyHit,

    ClosestHit,

    Miss,

    Callable,

    Mesh,

    Amplification,

    Node
}
