// /*
//  * @file GpuTextureTransfer.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\Models\GpuTextureTransfer.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file GpuTextureTransfer.cs
 * @description Identifies retained texture allocations for an ordered host copy or resolve.
 * @author Damon William
 * @date 2026-11-29
 */

namespace IraRationis.Graphics.Textures.Models;

internal sealed record GpuTextureTransfer(
    nint Source,
    long SourceGeneration,
    nint Destination,
    long DestinationGeneration,
    uint ResolveFormat = 0,
    GpuTextureSubresourceCopy? Subresources = null,
    TextureSource? DecorationInput = null,
    TextureSource? DecorationOutput = null,
    TextureTransferBackingProof? BackingProof = null,
    BlockCopyPlan? BlockCopy = null,
    BlockRegionCopyPlan? BlockRegion = null,
    bool CpuOrigin = false,
    bool DepthStencil = false);
