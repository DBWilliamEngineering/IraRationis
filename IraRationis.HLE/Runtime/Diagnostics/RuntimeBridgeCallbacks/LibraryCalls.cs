// /*
//  * @file LibraryCalls.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Diagnostics\RuntimeBridgeCallbacks\LibraryCalls.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.HLE.Interop;

namespace IraRationis.HLE.Runtime.Diagnostics.RuntimeBridgeCallbacks;

internal static unsafe partial class RuntimeBridgeCallbacks
{
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint LoadLibrary(
        char* name)
    {
        var incoming = NativeErrorState.Capture();

        var call = RuntimeBridgeDiagnostics.BeginLoad(
            name: (nint)name,
            unicode: true,
            flags: 0);

        incoming.Restore();

        var result = ((delegate* unmanaged[Stdcall]<char*, nint>)_loadLibrary)(name);
        var outgoing = NativeErrorState.Capture();

        try
        {
            RuntimeBridgeDiagnostics.EndLoad(
                call: call,
                result: result,
                error: outgoing.SystemError);

            return result;
        }
        finally
        {
            outgoing.Restore();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint LoadLibraryAnsi(
        byte* name)
    {
        var incoming = NativeErrorState.Capture();

        var call = RuntimeBridgeDiagnostics.BeginLoad(
            name: (nint)name,
            unicode: false,
            flags: 0);

        incoming.Restore();

        var result = ((delegate* unmanaged[Stdcall]<byte*, nint>)_loadLibraryAnsi)(name);
        var outgoing = NativeErrorState.Capture();

        try
        {
            RuntimeBridgeDiagnostics.EndLoad(
                call: call,
                result: result,
                error: outgoing.SystemError);

            return result;
        }
        finally
        {
            outgoing.Restore();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint LoadLibraryExtended(
        char* name,
        nint file,
        uint flags)
    {
        var incoming = NativeErrorState.Capture();

        var call = RuntimeBridgeDiagnostics.BeginLoad(
            name: (nint)name,
            unicode: true,
            flags: flags);

        incoming.Restore();

        var result = ((delegate* unmanaged[Stdcall]<char*, nint, uint, nint>)_loadLibraryExtended)(
            name,
            file,
            flags);

        var outgoing = NativeErrorState.Capture();

        try
        {
            RuntimeBridgeDiagnostics.EndLoad(
                call: call,
                result: result,
                error: outgoing.SystemError);

            return result;
        }
        finally
        {
            outgoing.Restore();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint LoadLibraryExtendedAnsi(
        byte* name,
        nint file,
        uint flags)
    {
        var incoming = NativeErrorState.Capture();

        var call = RuntimeBridgeDiagnostics.BeginLoad(
            name: (nint)name,
            unicode: false,
            flags: flags);

        incoming.Restore();

        var result =
            ((delegate* unmanaged[Stdcall]<byte*, nint, uint, nint>)_loadLibraryExtendedAnsi)(
                name,
                file,
                flags);

        var outgoing = NativeErrorState.Capture();

        try
        {
            RuntimeBridgeDiagnostics.EndLoad(
                call: call,
                result: result,
                error: outgoing.SystemError);

            return result;
        }
        finally
        {
            outgoing.Restore();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint GetProcAddress(
        nint module,
        byte* name)
    {
        var incoming = NativeErrorState.Capture();

        var call = RuntimeBridgeDiagnostics.BeginLookup(
            module: module,
            name: (nint)name);

        incoming.Restore();

        var result = ((delegate* unmanaged[Stdcall]<nint, byte*, nint>)_getProcAddress)(
            module,
            name);

        var outgoing = NativeErrorState.Capture();

        try
        {
            return RuntimeBridgeDiagnostics.EndLookup(
                call: call,
                module: module,
                name: (nint)name,
                result: result,
                error: outgoing.SystemError);
        }
        finally
        {
            outgoing.Restore();
        }
    }
}
