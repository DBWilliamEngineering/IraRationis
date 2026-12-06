// /*
//  * @file PipelineShader.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Shaders\Models\PipelineShader.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Shaders.Models;

internal sealed record PipelineShader(
    uint Stage,
    string Hash,
    ComputeShaderContainer Container);
