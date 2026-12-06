// /*
//  * @file NativeBufferRegion.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\NativeBufferRegion.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file NativeBufferRegion.cs
 * @description Describes a view of a contiguous backing proven by the workgroup caller.
 * @author Damon William
 * @date 2026-12-05
 * @details The caller proves distinct backing identities are disjoint.
 */

namespace IraRationis.Shaders.Compute.Workgroups;

public readonly record struct NativeBufferRegion(
    ulong BackingIdentity,
    ulong OffsetBytes,
    ulong LengthBytes,
    uint NativeStride,
    bool Writable);
