// /*
//  * @file BlockCopyPlan.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\Models\BlockCopyPlan.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Textures.Models;

/// <summary>Full-subresource, bit-preserving transfer in storage-element coordinates.</summary>
internal readonly record struct BlockCopyPlan(
    uint SourceFormat,
    uint DestinationFormat,
    uint SourceWidth,
    uint SourceHeight,
    uint DestinationWidth,
    uint DestinationHeight,
    uint SourceSubresource,
    uint DestinationSubresource,
    uint Rows,
    uint RowBytes,
    bool RequiresBridge);
