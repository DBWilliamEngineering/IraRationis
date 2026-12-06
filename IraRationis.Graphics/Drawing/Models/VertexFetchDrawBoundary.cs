// /*
//  * @file VertexFetchDrawBoundary.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\VertexFetchDrawBoundary.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Drawing.Models;

internal readonly record struct VertexFetchDrawBoundary(
    VertexFetchVertexUpload Upload,
    bool Complete);
