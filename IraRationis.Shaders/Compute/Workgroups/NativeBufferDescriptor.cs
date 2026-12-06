// /*
//  * @file NativeBufferDescriptor.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\NativeBufferDescriptor.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-05-2026::00:12:29
//  */

/*
 * @file NativeBufferDescriptor.cs
 * @description Maps a native table location to a staged buffer view.
 * @author Damon William
 * @date 2026-12-05
 * @details The effective address names an explicit binding and is never dereferenced by the reference executor.
 */

namespace IraRationis.Shaders.Compute.Workgroups;

public readonly record struct NativeBufferDescriptor(
    ulong TableAddress,
    uint ByteOffset,
    int ViewIndex)
{
    internal ulong Address
    {
        get
        {
            return TableAddress + ByteOffset;
        }
    }
}
