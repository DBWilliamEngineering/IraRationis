// /*
//  * @file GpuTextureSubresourceCopy.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\Models\GpuTextureSubresourceCopy.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file GpuTextureSubresourceCopy.cs
 * @description Identifies the source and destination mip of a whole-subresource GPU copy.
 * @author Damon William
 * @date 2026-11-29
 */

namespace IraRationis.Graphics.Textures.Models;

internal readonly record struct GpuTextureSubresourceCopy(
    uint Source,
    uint Destination,
    GpuTextureCopyRegion? Region = null);

internal readonly record struct GpuTextureCopyRegion(
    uint Left,
    uint Top,
    uint Right,
    uint Bottom,
    uint DestinationX,
    uint DestinationY,
    bool CoversDestination);
