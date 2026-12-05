/*
 * @file NativeBufferSegment.cs
 * @description Maps a canonical backing interval into the workgroup staging span.
 * @author Damon William
 * @date 2026-12-05
 */

namespace IraRationis.Shaders.Compute.Workgroups;

public readonly record struct NativeBufferSegment(ulong BackingIdentity, ulong OffsetBytes, ulong LengthBytes,
    int StagingWordOffset);
