// /*
//  * @file WindowsNative.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Memory\WindowsNative.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.ComponentModel;
using System.Runtime.InteropServices;
using IraRationis.Loader.Memory.Models;

namespace IraRationis.Loader.Memory;

internal static unsafe partial class WindowsNative
{
    internal const uint ReadWrite = 4;

    internal const uint ExecuteRead = 0x20;

    internal const uint ExecuteReadWrite = 0x40;

    internal const uint CommitReserve = 0x3000;

    internal const uint Release = 0x8000;

    internal static void Check(
        int result,
        string operation)
    {
        if (result == 0)
        {
            throw new Win32Exception(
                error: Marshal.GetLastPInvokeError(),
                message: operation);
        }
    }

    [LibraryImport(
         libraryName: "kernel32.dll",
         StringMarshalling = StringMarshalling.Utf16,
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial nint LoadLibraryExW(
        string name,
        nint file,
        uint flags);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial int FreeLibrary(
        nint module);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial nint GetProcAddress(
        nint module,
        byte* name);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial nint VirtualAlloc(
        nint address,
        nuint size,
        uint type,
        uint protection);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial int VirtualFree(
        nint address,
        nuint size,
        uint type);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial int VirtualProtect(
        nint address,
        nuint size,
        uint protection,
        uint* previous);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial int FlushInstructionCache(
        nint process,
        nint address,
        nuint size);

    [LibraryImport(libraryName: "kernel32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial nint GetCurrentProcess();

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial nuint VirtualQuery(
        nint address,
        WindowsNativeMemoryInformation* information,
        nuint length);
}
