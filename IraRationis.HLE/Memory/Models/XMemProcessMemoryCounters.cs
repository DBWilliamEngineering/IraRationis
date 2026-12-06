// /*
//  * @file XMemProcessMemoryCounters.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Memory\Models\XMemProcessMemoryCounters.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Memory.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct XMemProcessMemoryCounters
{
    public uint Size;

    public uint PageFaultCount;

    public nuint PeakWorkingSetSize;

    public nuint WorkingSetSize;

    public nuint QuotaPeakPagedPoolUsage;

    public nuint QuotaPagedPoolUsage;

    public nuint QuotaPeakNonPagedPoolUsage;

    public nuint QuotaNonPagedPoolUsage;

    public nuint PagefileUsage;

    public nuint PeakPagefileUsage;
}
