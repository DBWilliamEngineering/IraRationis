// /*
//  * @file WindowsMemoryStatus.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Core\Hardware\Models\WindowsMemoryStatus.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Core.Hardware.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct WindowsMemoryStatus
{
    public uint Length;

    public uint MemoryLoad;

    public ulong TotalPhysicalBytes;

    public ulong AvailablePhysicalBytes;

    public ulong TotalPageFileBytes;

    public ulong AvailablePageFileBytes;

    public ulong TotalVirtualBytes;

    public ulong AvailableVirtualBytes;

    public ulong AvailableExtendedVirtualBytes;
}
