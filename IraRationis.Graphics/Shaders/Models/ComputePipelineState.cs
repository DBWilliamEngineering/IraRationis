// /*
//  * @file ComputePipelineState.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Shaders\Models\ComputePipelineState.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Shaders.Models;

internal sealed record ComputePipelineState(
    nint Root,
    string Hash,
    ComputeShaderContainer Shader,
    uint Extensions = 0);
