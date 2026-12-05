/*
 * @file NativeWorkgroupImageBinding.cs
 * @description Associates a verified descriptor snapshot with an explicitly staged reference image.
 * @author Damon William
 * @date 2026-12-05
 */

namespace IraRationis.Shaders.Compute.Workgroups;

public readonly record struct NativeWorkgroupImageBinding(ulong Address, ReadOnlyMemory<uint> Descriptor,
    NativeWorkgroupImage Image);
