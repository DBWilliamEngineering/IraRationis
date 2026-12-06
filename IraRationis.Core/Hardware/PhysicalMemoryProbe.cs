// /*
//  * @file PhysicalMemoryProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Core\Hardware\PhysicalMemoryProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Runtime.InteropServices;
using IraRationis.Core.Hardware.Models;

namespace IraRationis.Core.Hardware;

internal static partial class PhysicalMemoryProbe
{
    internal static bool TryCapture(
        out WindowsMemoryStatus memoryStatus)
    {
        memoryStatus = new WindowsMemoryStatus
        {
            Length = (uint)Marshal.SizeOf<WindowsMemoryStatus>()
        };

        return OperatingSystem.IsWindows() && GlobalMemoryStatusEx(memoryStatus: ref memoryStatus);
    }

    [LibraryImport(libraryName: "kernel32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(
        ref WindowsMemoryStatus memoryStatus);
}
