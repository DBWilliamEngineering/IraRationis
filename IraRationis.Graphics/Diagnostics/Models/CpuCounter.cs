// /*
//  * @file CpuCounter.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Diagnostics\Models\CpuCounter.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Diagnostics.Models;

internal sealed class CpuCounter
{
    public long Calls;

    public long Completed;

    public long CpuTicks;

    public long Failed;

    public uint LastSampleThreadId;

    public long WallTicks;
}
