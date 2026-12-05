/*
 * @file NativeBufferRegion.cs
 * @description Describes a view of a contiguous backing proven by the workgroup caller.
 * @author Damon William
 * @date 2026-12-05
 * @details The caller proves distinct backing identities are disjoint.
 */

namespace IraRationis.Shaders.Compute.Workgroups;

public readonly record struct NativeBufferRegion(ulong BackingIdentity, ulong OffsetBytes, ulong LengthBytes,
    uint NativeStride, bool Writable);
