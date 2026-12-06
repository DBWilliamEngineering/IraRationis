// /*
//  * @file PersistentStorageNativeMethods.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Services\Storage\PersistentStorageNativeMethods.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Runtime.Services.Storage;

internal static partial class PersistentStorageNativeMethods
{
    [LibraryImport(
         libraryName: "kernel32.dll",
         EntryPoint = "GetDiskFreeSpaceExW",
         StringMarshalling = StringMarshalling.Utf16,
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial int GetDiskFreeSpace(
        string directory,
        out ulong availableBytes,
        out ulong totalBytes,
        out ulong totalFreeBytes);
}
