/*
 * @file GpuTextureSubresourceCopy.cs
 * @description Identifies the source and destination mip of a whole-subresource GPU copy.
 * @author Damon William
 * @date 2026-11-29
 */

namespace IraRationis.Graphics.Textures.Models;

internal readonly record struct GpuTextureSubresourceCopy(uint Source, uint Destination,
    GpuTextureCopyRegion? Region = null);

internal readonly record struct GpuTextureCopyRegion(uint Left, uint Top, uint Right, uint Bottom,
    uint DestinationX, uint DestinationY, bool CoversDestination);
