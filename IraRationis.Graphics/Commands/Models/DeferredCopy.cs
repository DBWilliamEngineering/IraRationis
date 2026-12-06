// SPDX-License-Identifier: GPL-3.0-or-later
// ABI signatures adapted from DexNom/VIctory crates/victory-gpu/src/list.rs.

using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.Commands.Models;

internal readonly record struct DeferredCopy(
    ulong Destination,
    ulong Source,
    ulong Size,
    LinearTextureTransfer? Texture = null,
    GpuTextureTransfer? GpuTexture = null,
    DecorationDilationBoundary? Dilation = null,
    WaveMipReductionBoundary? MipReduction = null,
    MaximumDepthDraw? DepthDownsample = null,
    DecorationAtlasDraw? DecorationAtlas = null,
    CapturedBlockEncoderBoundary? BlockEncoder = null,
    RegionSampleBoundary? RegionSample = null,
    LightingLookupDraw? LightingLookup = null,
    NativeBufferInitializationBoundary? BufferInitialization = null,
    RawBufferCoalescingBoundary? RawBufferCoalescing = null,
    HeapCompactionBoundary? HeapCompaction = null,
    HeapRelocationBoundary? HeapRelocation = null,
    NativeBufferStoreBoundary? BufferStore = null,
    SeparableFilterDraw? SeparableFilter = null,
    GpuColorReadback? ColorReadback = null);
