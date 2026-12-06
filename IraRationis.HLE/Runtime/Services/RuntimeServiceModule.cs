// /*
//  * @file RuntimeServiceModule.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Services\RuntimeServiceModule.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.HLE.Interop;
using IraRationis.HLE.Runtime.Diagnostics;
using IraRationis.HLE.Runtime.Models;

namespace IraRationis.HLE.Runtime.Services;

public static unsafe partial class RuntimeServiceModule
{
    public static HleModule Create()
    {
        return new HleModule(
            Name: "runtime-services",
            Dlls: ["kernel32.dll", "kernelbase.dll", "api-ms-win-core-libraryloader-*"],
            Exports:
            [
                new HleExport(
                    Name: "GetProcAddress",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<nint, byte*, nint>)&ResolveExport)
            ]);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint ResolveExport(
        nint module,
        byte* name)
    {
        var incoming = NativeErrorState.Capture();

        var call = RuntimeBridgeDiagnostics.BeginLookup(
            module: module,
            name: (nint)name);

        incoming.Restore();

        var original = GetProcAddress(
            module: module,
            name: name);

        var outgoing = NativeErrorState.Capture();

        try
        {
            var replacement = RuntimeServiceHost.Active?.ResolveExport(
                module: module,
                name: name,
                original: original);

            return RuntimeBridgeDiagnostics.EndLookup(
                call: call,
                module: module,
                name: (nint)name,
                result: original,
                error: outgoing.SystemError,
                explicitReturn: replacement);
        }
        catch
        {
            return original;
        }
        finally
        {
            outgoing.Restore();
        }
    }

    [LibraryImport(libraryName: "kernel32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint GetProcAddress(
        nint module,
        byte* name);
}
