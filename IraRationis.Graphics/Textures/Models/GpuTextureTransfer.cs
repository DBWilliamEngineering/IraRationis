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
