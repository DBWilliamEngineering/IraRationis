// /*
//  * @file DeferredCopy.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Commands\Models\DeferredCopy.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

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
    GpuColorReadback? ColorReadback = null,
    NativeQueryReadback? QueryReadback = null);
