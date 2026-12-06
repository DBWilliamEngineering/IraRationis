// /*
//  * @file RuntimeBridgeCallbacks.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Diagnostics\RuntimeBridgeCallbacks\RuntimeBridgeCallbacks.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.HLE.Interop;

namespace IraRationis.HLE.Runtime.Diagnostics.RuntimeBridgeCallbacks;

internal static unsafe partial class RuntimeBridgeCallbacks
{
    private static nint _loadLibrary;

    private static nint _loadLibraryAnsi;

    private static nint _loadLibraryExtended;

    private static nint _loadLibraryExtendedAnsi;

    private static nint _getProcAddress;

    private static nint _initialize;

    private static nint _initializeExtended;

    private static nint _initializeWithOptions;

    private static nint _query;

    internal static nint ObserveHostFunction(
        string library,
        string name,
        nint target)
    {
        if (target == 0 || !IsLoaderLibrary(library: library))
        {
            return target;
        }

        var errorState = NativeErrorState.Capture();

        try
        {
            return name switch
            {
                "LoadLibraryW" => Bind(
                    slot: ref _loadLibrary,
                    target: target,
                    callback: (nint)(delegate* unmanaged[Stdcall]<char*, nint>)&LoadLibrary,
                    name: name),
                "LoadLibraryA" => Bind(
                    slot: ref _loadLibraryAnsi,
                    target: target,
                    callback: (nint)(delegate* unmanaged[Stdcall]<byte*, nint>)&LoadLibraryAnsi,
                    name: name),
                "LoadLibraryExW" => Bind(
                    slot: ref _loadLibraryExtended,
                    target: target,
                    callback: (nint)(delegate* unmanaged[Stdcall]<char*, nint, uint, nint>)&LoadLibraryExtended,
                    name: name),
                "LoadLibraryExA" => Bind(
                    slot: ref _loadLibraryExtendedAnsi,
                    target: target,
                    callback: (nint)(delegate* unmanaged[Stdcall]<byte*, nint, uint, nint>)&LoadLibraryExtendedAnsi,
                    name: name),
                "GetProcAddress" => Bind(
                    slot: ref _getProcAddress,
                    target: target,
                    callback: (nint)(delegate* unmanaged[Stdcall]<nint, byte*, nint>)&GetProcAddress,
                    name: name),
                var _ => target
            };
        }
        finally
        {
            errorState.Restore();
        }
    }

    internal static nint ObserveRuntimeExport(
        string name,
        nint target)
    {
        if (target == 0)
        {
            return target;
        }

        var errorState = NativeErrorState.Capture();

        try
        {
            return name switch
            {
                "InitializeApiImpl" => Bind(
                    slot: ref _initialize,
                    target: target,
                    callback: (nint)(delegate* unmanaged[Stdcall]<ulong, ulong, int>)&Initialize,
                    name: name),
                "InitializeApiImplEx" => Bind(
                    slot: ref _initializeExtended,
                    target: target,
                    callback: (nint)(delegate* unmanaged[Stdcall]<ulong, ulong, ulong, int>)&InitializeExtended,
                    name: name),
                "InitializeApiImplEx2" => Bind(
                    slot: ref _initializeWithOptions,
                    target: target,
                    callback:
                    (nint)(delegate* unmanaged[Stdcall]<ulong, ulong, ulong, nint, int>)&InitializeWithOptions,
                    name: name),
                "QueryApiImpl" => Bind(
                    slot: ref _query,
                    target: target,
                    callback: (nint)(delegate* unmanaged[Stdcall]<nint, nint, nint, int>)&Query,
                    name: name),
                var _ => target
            };
        }
        finally
        {
            errorState.Restore();
        }
    }

    private static nint Bind(
        ref nint slot,
        nint target,
        nint callback,
        string name)
    {
        if (target == callback)
        {
            return target;
        }

        var existing = Interlocked.CompareExchange(
            location1: ref slot,
            value: target,
            comparand: 0);

        // Cached guest function pointers retain their original target for the process lifetime.
        // A different DLL/address is left untouched; no pinning, retargeting or extra loader reference.
        var returned = existing == 0 || existing == target
            ? callback
            : target;

        if (existing == 0 || existing != target)
        {
            RuntimeBridgeDiagnostics.NoteBinding(
                name: name,
                target: target,
                returned: returned);
        }

        return returned;
    }

    private static bool IsLoaderLibrary(
        string library)
    {
        return library.Equals(
                value: "kernel32.dll",
                comparisonType: StringComparison.OrdinalIgnoreCase)
            || library.Equals(
                value: "kernelbase.dll",
                comparisonType: StringComparison.OrdinalIgnoreCase)
            || library.StartsWith(
                value: "api-ms-win-core-libraryloader-",
                comparisonType: StringComparison.OrdinalIgnoreCase);
    }
}
