// /*
//  * @file KernelThreadModule.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Kernel\KernelThreadModule.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.HLE.Audio;
using IraRationis.HLE.Kernel.Models;
using IraRationis.HLE.Runtime.Models;
using IraRationis.Loader.Threads;

namespace IraRationis.HLE.Kernel;

public static unsafe partial class KernelThreadModule
{
    private static TitleThreads? _threads;

    public static HleModule Create(
        TitleThreads threads)
    {
        _threads = threads;

        return new HleModule(
            Name: "threads",
            Dlls:
            [
                "kernel32.dll", "kernelbase.dll", "api-ms-win-core-processthreads-*", "api-ms-win-core-libraryloader-*"
            ],
            Exports:
            [
                new HleExport(
                    Name: "CreateThread",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<nint, nuint, nint, nint, uint, uint*, nint>)
                    &CreateTitleThread),
                new HleExport(
                    Name: "DisableThreadLibraryCalls",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<nint, int>)&DisableThreadCalls)
            ]);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint CreateTitleThread(
        nint attributes,
        nuint stack,
        nint start,
        nint parameter,
        uint flags,
        uint* id)
    {
        try
        {
            if (start == 0)
            {
                SetLastError(error: 87);

                return 0;
            }

            var state = GCHandle.Alloc(
                value: new KernelThreadThreadStart(
                    Routine: start,
                    Parameter: parameter));

            var result = CreateThread(
                attributes: attributes,
                stack: stack,
                start: &ThreadEntry,
                parameter: GCHandle.ToIntPtr(value: state),
                flags: flags,
                id: id);

            if (result == 0)
            {
                var error = Marshal.GetLastPInvokeError();

                state.Free();

                SetLastError(error: (uint)error);
            }

            return result;
        }
        catch
        {
            SetLastError(error: 8);

            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint ThreadEntry(
        nint parameter)
    {
        try
        {
            var handle = GCHandle.FromIntPtr(value: parameter);
            var state = (KernelThreadThreadStart)handle.Target!;

            handle.Free();

            _threads!.NotifyThread(attaching: true);

            try
            {
                var routine = (delegate* unmanaged[Stdcall]<nint, uint>)state.Routine;

                using var audioScheduling = AudioMixerScheduling.TryEnter(
                    routine: state.Routine,
                    parameter: state.Parameter);

                return routine(state.Parameter);
            }
            finally
            {
                _threads!.NotifyThread(attaching: false);
            }
        }
        catch (Exception exception)
        {
            Environment.FailFast(
                message: "Native title thread failed.",
                exception: exception);

            return 1;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int DisableThreadCalls(
        nint module)
    {
        try
        {
            var result = _threads!.DisableThreadCalls(address: (nuint)module);

            if (result.HasValue)
            {
                if (!result.Value)
                {
                    SetLastError(error: 87);
                }

                return result.Value
                    ? 1
                    : 0;
            }

            return DisableThreadLibraryCalls(module: module);
        }
        catch
        {
            SetLastError(error: 87);

            return 0;
        }
    }

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint CreateThread(
        nint attributes,
        nuint stack,
        delegate* unmanaged[Stdcall]<nint, uint> start,
        nint parameter,
        uint flags,
        uint* id);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int DisableThreadLibraryCalls(
        nint module);

    [LibraryImport(libraryName: "kernel32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial void SetLastError(
        uint error);
}
