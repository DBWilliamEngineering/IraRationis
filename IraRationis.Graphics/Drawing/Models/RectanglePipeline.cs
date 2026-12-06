// /*
//  * @file RectanglePipeline.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\RectanglePipeline.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Drawing.Models;

internal sealed record RectanglePipeline(
    nint Root,
    nint Pipeline,
    VertexInputElement[] Elements,
    bool IndexedArray = false,
    bool DualMask = false,
    int IndexedVertexConstantBytes = 64,
    bool WritesDepth = false);
