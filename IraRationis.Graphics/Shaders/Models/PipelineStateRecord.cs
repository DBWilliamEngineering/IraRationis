// /*
//  * @file PipelineStateRecord.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Shaders\Models\PipelineStateRecord.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Shaders.Models;

// Only pointer-free state records are retained. Input elements have their own managed deep copy.
internal sealed record PipelineStateRecord(
    uint Kind,
    byte[] Bytes);
