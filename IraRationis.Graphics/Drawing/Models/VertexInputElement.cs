// /*
//  * @file VertexInputElement.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\VertexInputElement.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Drawing.Models;

internal sealed record VertexInputElement(
    string Name,
    uint Index,
    uint Format,
    uint Slot,
    uint Offset,
    uint Class,
    uint Step);
