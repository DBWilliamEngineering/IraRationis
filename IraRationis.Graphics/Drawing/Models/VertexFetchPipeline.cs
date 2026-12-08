// /*
//  * @file VertexFetchPipeline.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\VertexFetchPipeline.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Shaders.VertexFetch.Models;

namespace IraRationis.Graphics.Drawing.Models;

internal sealed record VertexFetchPipeline(
    VertexFetchShaderPair Pair,
    nint Root,
    nint Pipeline,
    uint ColorFormat,
    bool DepthBound,
    uint DepthStencilPlanes,
    bool DepthBoundsEnabled);
