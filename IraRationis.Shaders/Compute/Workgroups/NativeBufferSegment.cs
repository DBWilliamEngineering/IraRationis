// /*
//  * @file NativeBufferSegment.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\NativeBufferSegment.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file NativeBufferSegment.cs
 * @description Maps a canonical backing interval into the workgroup staging span.
 * @author Damon William
 * @date 2026-12-05
 */

namespace IraRationis.Shaders.Compute.Workgroups;

public readonly record struct NativeBufferSegment(
    ulong BackingIdentity,
    ulong OffsetBytes,
    ulong LengthBytes,
    int StagingWordOffset);
