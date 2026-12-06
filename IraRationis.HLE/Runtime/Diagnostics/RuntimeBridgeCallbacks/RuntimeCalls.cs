// /*
//  * @file RuntimeCalls.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Diagnostics\RuntimeBridgeCallbacks\RuntimeCalls.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.HLE.Interop;
using IraRationis.HLE.Runtime.Diagnostics.Models;

namespace IraRationis.HLE.Runtime.Diagnostics.RuntimeBridgeCallbacks;

internal static unsafe partial class RuntimeBridgeCallbacks
{
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Initialize(
        ulong firstVersion,
        ulong secondVersion)
    {
        var incoming = NativeErrorState.Capture();

        var call = RuntimeBridgeDiagnostics.BeginInitialization(
            operation: RuntimeBridgeOperation.Initialize,
            firstVersion: firstVersion,
            secondVersion: secondVersion);

        incoming.Restore();

        var result = ((delegate* unmanaged[Stdcall]<ulong, ulong, int>)_initialize)(
            firstVersion,
            secondVersion);

        var outgoing = NativeErrorState.Capture();

        try
        {
            RuntimeBridgeDiagnostics.EndResult(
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
    private static int InitializeExtended(
        ulong firstVersion,
        ulong secondVersion,
        ulong flags)
    {
        var incoming = NativeErrorState.Capture();

        var call = RuntimeBridgeDiagnostics.BeginInitialization(
            operation: RuntimeBridgeOperation.InitializeEx,
            firstVersion: firstVersion,
            secondVersion: secondVersion,
            flags: flags);

        incoming.Restore();

        var result = ((delegate* unmanaged[Stdcall]<ulong, ulong, ulong, int>)_initializeExtended)(
            firstVersion,
            secondVersion,
            flags);

        var outgoing = NativeErrorState.Capture();

        try
        {
            RuntimeBridgeDiagnostics.EndResult(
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
    private static int InitializeWithOptions(
        ulong firstVersion,
        ulong secondVersion,
        ulong flags,
        nint options)
    {
        var incoming = NativeErrorState.Capture();

        var call = RuntimeBridgeDiagnostics.BeginInitialization(
            operation: RuntimeBridgeOperation.InitializeEx2,
            firstVersion: firstVersion,
            secondVersion: secondVersion,
            flags: flags,
            options: options);

        incoming.Restore();

        var result = ((delegate* unmanaged[Stdcall]<ulong, ulong, ulong, nint, int>)_initializeWithOptions)(
            firstVersion,
            secondVersion,
            flags,
            options);

        var outgoing = NativeErrorState.Capture();

        try
        {
            RuntimeBridgeDiagnostics.EndResult(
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
    private static int Query(
        nint provider,
        nint requestedInterface,
        nint output)
    {
        var incoming = NativeErrorState.Capture();

        var call = RuntimeBridgeDiagnostics.BeginQuery(
            provider: provider,
            requestedInterface: requestedInterface,
            output: output);

        incoming.Restore();

        var result =
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, int>)_query)(
                provider,
                requestedInterface,
                output);

        var outgoing = NativeErrorState.Capture();

        try
        {
            RuntimeBridgeDiagnostics.EndResult(
                call: call,
                result: result,
                error: outgoing.SystemError,
                output: output);

            return result;
        }
        finally
        {
            outgoing.Restore();
        }
    }
}
