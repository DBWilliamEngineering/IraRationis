// /*
//  * @file RectangleDrawBoundary.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\RectangleDrawBoundary.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Drawing.Models;

internal readonly record struct RectangleDrawBoundary(
    RectangleUpload Upload,
    bool Complete);
