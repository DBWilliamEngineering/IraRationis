// /*
//  * @file FileSystemModule.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Storage\FileSystemModule.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.HLE.Runtime.Models;

namespace IraRationis.HLE.Storage;

public static unsafe partial class FileSystemModule
{
    private static readonly Lock Gate = new();

    private static readonly Dictionary<char, string> Drives = [];

    public static void Mount(
        char letter,
        string root)
    {
        letter = char.ToUpperInvariant(c: letter);

        if (letter is < 'A' or > 'Z')
        {
            throw new ArgumentOutOfRangeException(paramName: nameof(letter));
        }

        lock (Gate)
        {
            Drives[key: letter] = Path.GetFullPath(path: root);
        }
    }

    public static string? Translate(
        string? path)
    {
        if (string.IsNullOrEmpty(value: path))
        {
            return null;
        }

        var verbatim = path.StartsWith(
            value: @"\\?\",
            comparisonType: StringComparison.Ordinal);

        var tail = verbatim
            ? path[4..]
            : path;

        if (tail.Length < 2 || tail[index: 1] != ':')
        {
            return null;
        }

        var letter = char.ToUpperInvariant(c: tail[index: 0]);
        var root = (string?)null;

        lock (Gate)
        {
            _ = Drives.TryGetValue(
                key: letter,
                value: out root);
        }

        if (root is null)
        {
            return null;
        }

        // Normalize relative components within the virtual root. This is not a sandbox:
        // junctions and unmounted paths may still refer to the host file system.
        var parts = new List<string>();

        foreach (var part in tail[2..]
                     .Split(
                         separator: ['\\', '/'],
                         options: StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".")
            {
                continue;
            }

            if (part == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(index: parts.Count - 1);
                }

                continue;
            }

            parts.Add(item: part);
        }

        var mapped = root.TrimEnd(
                '\\',
                '/')
            + "\\"
            + string.Join(
                separator: '\\',
                values: parts);

        if ((verbatim || mapped.Length >= 248)
            && !mapped.StartsWith(
                value: @"\\?\",
                comparisonType: StringComparison.Ordinal))
        {
            mapped = mapped.StartsWith(
                value: @"\\",
                comparisonType: StringComparison.Ordinal)
                ? @"\\?\UNC\" + mapped[2..]
                : @"\\?\" + mapped;
        }

        return mapped;
    }

    private static string? TranslateWide(
        char* path)
    {
        return path == null
            ? null
            : Translate(path: new string(value: path));
    }

    private static string? TranslateNarrow(
        byte* path)
    {
        return path == null
            ? null
            : Translate(path: Marshal.PtrToStringAnsi(ptr: (nint)path));
    }

    public static HleModule Create()
    {
        return new HleModule(
            Name: "files",
            Dlls: ["kernel32.dll", "kernelbase.dll", "api-ms-win-core-file-*", "api-ms-win-core-processenvironment-*"],
            Exports:
            [
                new HleExport(
                    Name: "CreateFileW",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<char*, uint, uint, nint, uint, uint, nint, nint>)
                    &OverrideCreateFileW),
                new HleExport(
                    Name: "CreateFile2",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<char*, uint, uint, uint, nint, nint>)
                    &OverrideCreateFile2),
                new HleExport(
                    Name: "GetFileAttributesW",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<char*, uint>)&OverrideGetFileAttributesW),
                new HleExport(
                    Name: "GetFileAttributesExW",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<char*, int, nint, int>)&OverrideGetFileAttributesExW),
                new HleExport(
                    Name: "SetFileAttributesW",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<char*, uint, int>)&OverrideSetFileAttributesW),
                new HleExport(
                    Name: "DeleteFileW",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<char*, int>)&OverrideDeleteFileW),
                new HleExport(
                    Name: "RemoveDirectoryW",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<char*, int>)&OverrideRemoveDirectoryW),
                new HleExport(
                    Name: "CreateDirectoryW",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<char*, nint, int>)&OverrideCreateDirectoryW),
                new HleExport(
                    Name: "GetDiskFreeSpaceExW",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<char*, ulong*, ulong*, ulong*, int>)
                    &OverrideGetDiskFreeSpaceExW),
                new HleExport(
                    Name: "GetDiskFreeSpaceW",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<char*, uint*, uint*, uint*, uint*, int>)
                    &OverrideGetDiskFreeSpaceW),
                new HleExport(
                    Name: "FindFirstFileW",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<char*, nint, nint>)&OverrideFindFirstFileW),
                new HleExport(
                    Name: "FindFirstFileExW",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<char*, int, nint, int, nint, uint, nint>)
                    &OverrideFindFirstFileExW),
                new HleExport(
                    Name: "CreateFileA",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<byte*, uint, uint, nint, uint, uint, nint, nint>)
                    &OverrideCreateFileA),
                new HleExport(
                    Name: "GetFileAttributesA",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<byte*, uint>)&OverrideGetFileAttributesA),
                new HleExport(
                    Name: "DeleteFileA",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<byte*, int>)&OverrideDeleteFileA),
                new HleExport(
                    Name: "MoveFileExW",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<char*, char*, uint, int>)&OverrideMoveFileExW)
            ]);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint OverrideCreateFileW(
        char* path,
        uint access,
        uint share,
        nint security,
        uint disposition,
        uint flags,
        nint template)
    {
        try
        {
            var translated = TranslateWide(path: path);

            fixed (char* mapped = translated)
            {
                var result = CreateFileW(
                    path: translated is null
                        ? path
                        : mapped,
                    access: access,
                    share: share,
                    security: security,
                    disposition: disposition,
                    flags: flags,
                    template: template);

                SetLastError(error: (uint)Marshal.GetLastPInvokeError());

                return result;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or OutOfMemoryException)
        {
            SetLastError(error: 123);

            return -1;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint OverrideCreateFile2(
        char* path,
        uint access,
        uint share,
        uint disposition,
        nint parameters)
    {
        try
        {
            var translated = TranslateWide(path: path);

            fixed (char* mapped = translated)
            {
                var result = CreateFile2(
                    path: translated is null
                        ? path
                        : mapped,
                    access: access,
                    share: share,
                    disposition: disposition,
                    parameters: parameters);

                SetLastError(error: (uint)Marshal.GetLastPInvokeError());

                return result;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or OutOfMemoryException)
        {
            SetLastError(error: 123);

            return -1;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint OverrideGetFileAttributesW(
        char* path)
    {
        try
        {
            var translated = TranslateWide(path: path);

            fixed (char* mapped = translated)
            {
                var result = GetFileAttributesW(
                    path: translated is null
                        ? path
                        : mapped);

                SetLastError(error: (uint)Marshal.GetLastPInvokeError());

                return result;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or OutOfMemoryException)
        {
            SetLastError(error: 123);

            return uint.MaxValue;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OverrideGetFileAttributesExW(
        char* path,
        int level,
        nint information)
    {
        try
        {
            var translated = TranslateWide(path: path);

            fixed (char* mapped = translated)
            {
                var result = GetFileAttributesExW(
                    path: translated is null
                        ? path
                        : mapped,
                    level: level,
                    information: information);

                SetLastError(error: (uint)Marshal.GetLastPInvokeError());

                return result;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or OutOfMemoryException)
        {
            SetLastError(error: 123);

            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OverrideSetFileAttributesW(
        char* path,
        uint attributes)
    {
        try
        {
            var translated = TranslateWide(path: path);

            fixed (char* mapped = translated)
            {
                var result = SetFileAttributesW(
                    path: translated is null
                        ? path
                        : mapped,
                    attributes: attributes);

                SetLastError(error: (uint)Marshal.GetLastPInvokeError());

                return result;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or OutOfMemoryException)
        {
            SetLastError(error: 123);

            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OverrideDeleteFileW(
        char* path)
    {
        try
        {
            var translated = TranslateWide(path: path);

            fixed (char* mapped = translated)
            {
                var result = DeleteFileW(
                    path: translated is null
                        ? path
                        : mapped);

                SetLastError(error: (uint)Marshal.GetLastPInvokeError());

                return result;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or OutOfMemoryException)
        {
            SetLastError(error: 123);

            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OverrideRemoveDirectoryW(
        char* path)
    {
        try
        {
            var translated = TranslateWide(path: path);

            fixed (char* mapped = translated)
            {
                var result = RemoveDirectoryW(
                    path: translated is null
                        ? path
                        : mapped);

                SetLastError(error: (uint)Marshal.GetLastPInvokeError());

                return result;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or OutOfMemoryException)
        {
            SetLastError(error: 123);

            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OverrideCreateDirectoryW(
        char* path,
        nint security)
    {
        try
        {
            var translated = TranslateWide(path: path);

            fixed (char* mapped = translated)
            {
                var result = CreateDirectoryW(
                    path: translated is null
                        ? path
                        : mapped,
                    security: security);

                SetLastError(error: (uint)Marshal.GetLastPInvokeError());

                return result;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or OutOfMemoryException)
        {
            SetLastError(error: 123);

            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OverrideGetDiskFreeSpaceExW(
        char* path,
        ulong* available,
        ulong* total,
        ulong* free)
    {
        try
        {
            var translated = TranslateWide(path: path);

            fixed (char* mapped = translated)
            {
                var result = GetDiskFreeSpaceExW(
                    path: translated is null
                        ? path
                        : mapped,
                    available: available,
                    total: total,
                    free: free);

                SetLastError(error: (uint)Marshal.GetLastPInvokeError());

                return result;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or OutOfMemoryException)
        {
            SetLastError(error: 123);

            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OverrideGetDiskFreeSpaceW(
        char* path,
        uint* sectors,
        uint* bytes,
        uint* free,
        uint* total)
    {
        try
        {
            var translated = TranslateWide(path: path);

            fixed (char* mapped = translated)
            {
                var result = GetDiskFreeSpaceW(
                    path: translated is null
                        ? path
                        : mapped,
                    sectors: sectors,
                    bytes: bytes,
                    free: free,
                    total: total);

                SetLastError(error: (uint)Marshal.GetLastPInvokeError());

                return result;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or OutOfMemoryException)
        {
            SetLastError(error: 123);

            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint OverrideFindFirstFileW(
        char* path,
        nint data)
    {
        try
        {
            var translated = TranslateWide(path: path);

            fixed (char* mapped = translated)
            {
                var result = FindFirstFileW(
                    path: translated is null
                        ? path
                        : mapped,
                    data: data);

                SetLastError(error: (uint)Marshal.GetLastPInvokeError());

                return result;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or OutOfMemoryException)
        {
            SetLastError(error: 123);

            return -1;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint OverrideFindFirstFileExW(
        char* path,
        int level,
        nint data,
        int search,
        nint filter,
        uint flags)
    {
        try
        {
            var translated = TranslateWide(path: path);

            fixed (char* mapped = translated)
            {
                var result = FindFirstFileExW(
                    path: translated is null
                        ? path
                        : mapped,
                    level: level,
                    data: data,
                    search: search,
                    filter: filter,
                    flags: flags);

                SetLastError(error: (uint)Marshal.GetLastPInvokeError());

                return result;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or OutOfMemoryException)
        {
            SetLastError(error: 123);

            return -1;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint OverrideCreateFileA(
        byte* path,
        uint access,
        uint share,
        nint security,
        uint disposition,
        uint flags,
        nint template)
    {
        try
        {
            var translated = TranslateNarrow(path: path);

            if (translated is null)
            {
                var result = CreateFileA(
                    path: path,
                    access: access,
                    share: share,
                    security: security,
                    disposition: disposition,
                    flags: flags,
                    template: template);

                SetLastError(error: (uint)Marshal.GetLastPInvokeError());

                return result;
            }

            fixed (char* mapped = translated)
            {
                var result = CreateFileW(
                    path: mapped,
                    access: access,
                    share: share,
                    security: security,
                    disposition: disposition,
                    flags: flags,
                    template: template);

                SetLastError(error: (uint)Marshal.GetLastPInvokeError());

                return result;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or OutOfMemoryException)
        {
            SetLastError(error: 123);

            return -1;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint OverrideGetFileAttributesA(
        byte* path)
    {
        try
        {
            var translated = TranslateNarrow(path: path);

            if (translated is null)
            {
                var result = GetFileAttributesA(path: path);

                SetLastError(error: (uint)Marshal.GetLastPInvokeError());

                return result;
            }

            fixed (char* mapped = translated)
            {
                var result = GetFileAttributesW(path: mapped);

                SetLastError(error: (uint)Marshal.GetLastPInvokeError());

                return result;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or OutOfMemoryException)
        {
            SetLastError(error: 123);

            return uint.MaxValue;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OverrideDeleteFileA(
        byte* path)
    {
        try
        {
            var translated = TranslateNarrow(path: path);

            if (translated is null)
            {
                var result = DeleteFileA(path: path);

                SetLastError(error: (uint)Marshal.GetLastPInvokeError());

                return result;
            }

            fixed (char* mapped = translated)
            {
                var result = DeleteFileW(path: mapped);

                SetLastError(error: (uint)Marshal.GetLastPInvokeError());

                return result;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or OutOfMemoryException)
        {
            SetLastError(error: 123);

            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OverrideMoveFileExW(
        char* from,
        char* destination,
        uint flags)
    {
        try
        {
            var translatedFrom = TranslateWide(path: from);
            var translatedTo = TranslateWide(path: destination);

            fixed (char* mappedFrom = translatedFrom, mappedTo = translatedTo)
            {
                var result = MoveFileExW(
                    from: translatedFrom is null
                        ? from
                        : mappedFrom,
                    destination: translatedTo is null
                        ? destination
                        : mappedTo,
                    flags: flags);

                SetLastError(error: (uint)Marshal.GetLastPInvokeError());

                return result;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or OutOfMemoryException)
        {
            SetLastError(error: 123);

            return 0;
        }
    }

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint CreateFileW(
        char* path,
        uint access,
        uint share,
        nint security,
        uint disposition,
        uint flags,
        nint template);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint CreateFile2(
        char* path,
        uint access,
        uint share,
        uint disposition,
        nint parameters);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial uint GetFileAttributesW(
        char* path);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int GetFileAttributesExW(
        char* path,
        int level,
        nint information);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int SetFileAttributesW(
        char* path,
        uint attributes);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int DeleteFileW(
        char* path);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int RemoveDirectoryW(
        char* path);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int CreateDirectoryW(
        char* path,
        nint security);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int GetDiskFreeSpaceExW(
        char* path,
        ulong* available,
        ulong* total,
        ulong* free);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int GetDiskFreeSpaceW(
        char* path,
        uint* sectors,
        uint* bytes,
        uint* free,
        uint* total);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint FindFirstFileW(
        char* path,
        nint data);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint FindFirstFileExW(
        char* path,
        int level,
        nint data,
        int search,
        nint filter,
        uint flags);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint CreateFileA(
        byte* path,
        uint access,
        uint share,
        nint security,
        uint disposition,
        uint flags,
        nint template);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial uint GetFileAttributesA(
        byte* path);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int DeleteFileA(
        byte* path);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int MoveFileExW(
        char* from,
        char* destination,
        uint flags);

    [LibraryImport(libraryName: "kernel32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial void SetLastError(
        uint error);
}
