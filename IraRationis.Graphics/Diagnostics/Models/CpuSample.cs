// /*
//  * @file CpuSample.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Diagnostics\Models\CpuSample.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Diagnostics.Models;

internal readonly record struct CpuSample(
    uint ThreadId,
    long CpuTicks,
    long WallTimestamp);
