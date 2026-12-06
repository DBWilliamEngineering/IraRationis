// /*
//  * @file NativeWorkgroupImageBinding.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\NativeWorkgroupImageBinding.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file NativeWorkgroupImageBinding.cs
 * @description Associates a verified descriptor snapshot with an explicitly staged reference image.
 * @author Damon William
 * @date 2026-12-05
 */

namespace IraRationis.Shaders.Compute.Workgroups;

public readonly record struct NativeWorkgroupImageBinding(
    ulong Address,
    ReadOnlyMemory<uint> Descriptor,
    NativeWorkgroupImage Image);
