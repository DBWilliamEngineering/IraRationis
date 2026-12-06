// /*
//  * @file KernelImageModule.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Kernel\KernelImageModule.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.HLE.Runtime;
using IraRationis.HLE.Runtime.Models;

namespace IraRationis.HLE.Kernel;

public static unsafe partial class KernelImageModule
{
    public static HleModule Create()
    {
        return new HleModule(
            Name: "images",
            Dlls: ["kernel32.dll", "kernelbase.dll", "api-ms-win-core-libraryloader-*"],
            Exports:
            [
                new HleExport(
                    Name: "GetModuleHandleW",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<char*, nint>)&GetTitleModuleW),
                new HleExport(
                    Name: "GetModuleHandleA",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<byte*, nint>)&GetTitleModuleA),
                new HleExport(
                    Name: "GetModuleFileNameW",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<nint, char*, uint, uint>)&GetTitlePathW),
                new HleExport(
                    Name: "GetModuleFileNameA",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<nint, byte*, uint, uint>)&GetTitlePathA)
            ]);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint GetTitleModuleW(
        char* name)
    {
        try
        {
            if (name == null)
            {
                return (nint)(RuntimeState.MainImage ?? 0);
            }

            var file = Path.GetFileName(path: new string(value: name));
            var address = RuntimeState.FindImage(file: file);

            return address.HasValue
                ? (nint)address.Value
                : GetModuleHandleW(name: name);
        }
        catch
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint GetTitleModuleA(
        byte* name)
    {
        try
        {
            if (name == null)
            {
                return (nint)(RuntimeState.MainImage ?? 0);
            }

            var file = Path.GetFileName(path: Marshal.PtrToStringAnsi(ptr: (nint)name) ?? string.Empty);
            var address = RuntimeState.FindImage(file: file);

            return address.HasValue
                ? (nint)address.Value
                : GetModuleHandleA(name: name);
        }
        catch
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint GetTitlePathW(
        nint module,
        char* buffer,
        uint size)
    {
        try
        {
            var path = RuntimeState.GetImagePath(
                address: module == 0
                    ? RuntimeState.MainImage ?? 0
                    : (nuint)module);

            if (path is null)
            {
                return GetModuleFileNameW(
                    module: module,
                    path: buffer,
                    size: size);
            }

            if (size == 0 || buffer == null)
            {
                return 0;
            }

            var length = Math.Min(
                val1: path.Length,
                val2: checked((int)size) - 1);

            path
                .AsSpan(
                    start: 0,
                    length: length)
                .CopyTo(
                    destination: new Span<char>(
                        pointer: buffer,
                        length: length));

            buffer[length] = '\0';

            if (length < path.Length)
            {
                SetLastError(error: 122);

                return size;
            }

            return (uint)length;
        }
        catch
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint GetTitlePathA(
        nint module,
        byte* buffer,
        uint size)
    {
        try
        {
            var path = RuntimeState.GetImagePath(
                address: module == 0
                    ? RuntimeState.MainImage ?? 0
                    : (nuint)module);

            if (path is null)
            {
                return GetModuleFileNameA(
                    module: module,
                    path: buffer,
                    size: size);
            }

            if (size == 0 || buffer == null)
            {
                return 0;
            }

            // CP_ACP preserves Win32 ANSI semantics rather than assuming UTF-8.
            fixed (char* text = path)
            {
                var required = WideCharToMultiByte(
                    codePage: 0,
                    flags: 0,
                    wide: text,
                    wideLength: path.Length,
                    output: null,
                    outputLength: 0,
                    defaultChar: null,
                    usedDefault: null);

                if (required == 0 && path.Length > 0)
                {
                    return 0;
                }

                var bytes = new byte[required];

                fixed (byte* output = bytes)
                {
                    if (required > 0
                        && WideCharToMultiByte(
                            codePage: 0,
                            flags: 0,
                            wide: text,
                            wideLength: path.Length,
                            output: output,
                            outputLength: required,
                            defaultChar: null,
                            usedDefault: null)
                        != required)
                    {
                        return 0;
                    }
                }

                var length = Math.Min(
                    val1: required,
                    val2: checked((int)size) - 1);

                bytes
                    .AsSpan(
                        start: 0,
                        length: length)
                    .CopyTo(
                        destination: new Span<byte>(
                            pointer: buffer,
                            length: length));

                buffer[length] = 0;

                if (length < required)
                {
                    SetLastError(error: 122);

                    return size;
                }

                return (uint)length;
            }
        }
        catch
        {
            return 0;
        }
    }

    [LibraryImport(libraryName: "kernel32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint GetModuleHandleW(
        char* name);

    [LibraryImport(libraryName: "kernel32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint GetModuleHandleA(
        byte* name);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial uint GetModuleFileNameW(
        nint module,
        char* path,
        uint size);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial uint GetModuleFileNameA(
        nint module,
        byte* path,
        uint size);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int WideCharToMultiByte(
        uint codePage,
        uint flags,
        char* wide,
        int wideLength,
        byte* output,
        int outputLength,
        byte* defaultChar,
        int* usedDefault);

    [LibraryImport(libraryName: "kernel32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial void SetLastError(
        uint error);
}
