// /*
//  * @file IntegerWorkgroupBuffer.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\IntegerWorkgroupBuffer.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-03-2026::22:12:28
//  */

/*
 * @file IntegerWorkgroupBuffer.cs
 * @description Identifies the staged range and native stride behind a workgroup descriptor.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Shaders.Compute.Workgroups;

internal readonly record struct IntegerWorkgroupBuffer(
    int Start,
    int Words,
    uint Stride,
    bool Writable);
