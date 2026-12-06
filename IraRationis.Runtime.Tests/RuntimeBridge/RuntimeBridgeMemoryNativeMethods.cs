// /*
//  * @file RuntimeBridgeMemoryNativeMethods.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\RuntimeBridge\RuntimeBridgeMemoryNativeMethods.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;
using IraRationis.HLE.Runtime.Diagnostics.Models;

namespace IraRationis.Runtime.Tests.RuntimeBridge;

internal static unsafe partial class RuntimeBridgeMemoryNativeMethods
{
    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial nint VirtualAlloc(
        nint address,
        nuint size,
        uint allocationType,
        uint protection);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial int VirtualProtect(
        nint address,
        nuint size,
        uint protection,
        out uint previousProtection);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial nuint VirtualQuery(
        nint address,
        RuntimeBridgeMemoryInformation* information,
        nuint size);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial int VirtualFree(
        nint address,
        nuint size,
        uint freeType);
}
