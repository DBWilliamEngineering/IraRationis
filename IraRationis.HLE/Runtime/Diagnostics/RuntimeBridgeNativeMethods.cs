// /*
//  * @file RuntimeBridgeNativeMethods.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Diagnostics\RuntimeBridgeNativeMethods.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Runtime.Diagnostics;

internal static unsafe partial class RuntimeBridgeNativeMethods
{
    internal static string? GetModulePath(
        nint module)
    {
        Span<char> path = stackalloc char[512];

        fixed (char* destination = path)
        {
            var length = GetModuleFileNameW(
                module: module,
                path: destination,
                capacity: (uint)path.Length);

            return length is > 0 && length < path.Length
                ? new string(value: path[..(int)length])
                : null;
        }
    }

    [LibraryImport(libraryName: "kernel32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial uint GetModuleFileNameW(
        nint module,
        char* path,
        uint capacity);
}
