// /*
//  * @file GraphicsPipelineMetadata.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Shaders\Models\GraphicsPipelineMetadata.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Drawing.Models;

namespace IraRationis.Graphics.Shaders.Models;

internal sealed record GraphicsPipelineMetadata(
    nint Root,
    List<PipelineShader> Shaders,
    List<PipelineStateRecord> State,
    bool IsStream,
    bool CompleteStream,
    string? IncompleteReason = null,
    VertexInputElement[]? InputLayout = null,
    bool EntityMaskClearDepth = false);
