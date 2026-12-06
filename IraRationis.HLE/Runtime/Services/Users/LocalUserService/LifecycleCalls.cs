// /*
//  * @file LifecycleCalls.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Services\Users\LocalUserService\LifecycleCalls.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.HLE.Runtime.Services.Async.Models;
using IraRationis.HLE.Runtime.Services.Users.Models;

namespace IraRationis.HLE.Runtime.Services.Users.LocalUserService;

internal sealed unsafe partial class LocalUserService
{
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int AddAsync(
        nint self,
        uint options,
        XAsyncBlock* block)
    {
        if (block == null || (options & ~7U) != 0 || (options & 5) == 5 || (options & 3) == 3)
        {
            return RuntimeServiceResult.InvalidArgument;
        }

        try
        {
            var instance = FromObject(self: self);

            instance._trace.Write(
                operation: "UserAddBegin",
                details: $"options=0x{options:X}; block=0x{(nint)block:X}; queue=0x{block->Queue:X}; offline=True");

            var operation = new LocalUserAddOperation(
                asyncService: instance._async,
                users: instance._users,
                trace: instance._trace);

            return operation.Start(
                block: block,
                identity: instance._baseObject.Address);
        }
        catch
        {
            return RuntimeServiceResult.Failure;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int AddResult(
        nint self,
        XAsyncBlock* block,
        nint* output)
    {
        if (output == null || block == null)
        {
            return RuntimeServiceResult.InvalidArgument;
        }

        *output = 0;

        try
        {
            var instance = FromObject(self: self);

            var result = instance._async.GetResult(
                asyncBlock: block,
                identity: instance._baseObject.Address,
                bufferSize: (nuint)sizeof(nint),
                buffer: (nint)output,
                bufferUsed: null);

            instance._trace.Write(
                operation: "UserAddResult",
                details: $"block=0x{(nint)block:X}; hresult=0x{unchecked((uint)result):X8}; handle=0x{*output:X}");

            return result;
        }
        catch
        {
            return RuntimeServiceResult.Failure;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int RegisterChange(
        nint self,
        nint queue,
        nint context,
        nint callback,
        ulong* token)
    {
        if (token == null || callback == 0)
        {
            return RuntimeServiceResult.InvalidArgument;
        }

        *token = 0;

        try
        {
            var instance = FromObject(self: self);

            lock (instance._registrationGate)
            {
                if (instance._registrations.Count >= 256 || instance._nextRegistration == ulong.MaxValue)
                {
                    return RuntimeServiceResult.OutOfMemory;
                }

                var registration = new LocalUserChangeRegistration(
                    Queue: queue,
                    Context: context,
                    Callback: callback);

                var nextToken = ++instance._nextRegistration;

                instance._registrations.Add(
                    key: nextToken,
                    value: registration);

                *token = nextToken;
            }

            // Initial Add completion is not a SignedInAgain event. This local profile is immutable.
            //TODO: Damon William William -> Add queued notifications and unregister draining before introducing profile changes or sign-out.
            instance._trace.Write(
                operation: "UserChangeRegistered",
                details: $"token={*token}; queue=0x{queue:X}; mutableProfile=False");

            return RuntimeServiceResult.Success;
        }
        catch
        {
            return RuntimeServiceResult.Failure;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static byte UnregisterChange(
        nint self,
        ulong token,
        byte wait)
    {
        var instance = FromObject(self: self);

        lock (instance._registrationGate)
        {
            return instance._registrations.Remove(key: token)
                ? (byte)1
                : (byte)0;
        }
    }
}
