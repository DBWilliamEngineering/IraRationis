// /*
//  * @file IndexedUploadPlan.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\IndexedUploadPlan.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Drawing.Models;

// The vertex view is kept at its original origin so signed base-vertex
// arithmetic and SV_VertexID remain correct. Only the selected index range
// is staged. The caller must establish CPU authority before uploading.
internal sealed record IndexedUploadPlan(
    ulong IndexAddress,
    uint IndexFormat,
    int VertexBytes,
    uint VertexStride,
    int IndexOffset,
    int IndexBytes,
    int Capacity,
    int BaseVertex);
