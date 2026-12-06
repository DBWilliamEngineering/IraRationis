// /*
//  * @file LocalUserAddOperation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Services\Users\LocalUserAddOperation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.HLE.Runtime.Services.Async;
using IraRationis.HLE.Runtime.Services.Async.Models;

namespace IraRationis.HLE.Runtime.Services.Users;

internal sealed unsafe class LocalUserAddOperation
{
    private readonly HostRuntimeAsyncService _async;

    private readonly RuntimeServiceTrace _trace;

    private readonly LocalUserDirectory _users;

    private int _completed;

    private nint _context;

    internal LocalUserAddOperation(
        HostRuntimeAsyncService asyncService,
        LocalUserDirectory users,
        RuntimeServiceTrace trace)
    {
        _async = asyncService;
        _users = users;
        _trace = trace;
    }

    internal int Start(
        XAsyncBlock* block,
        nint identity)
    {
        _context = GCHandle.ToIntPtr(value: GCHandle.Alloc(value: this));

        try
        {
            var result = _async.Begin(
                asyncBlock: block,
                context: _context,
                identity: identity,
                identityName: null,
                providerCallback:
                (nint)(delegate* unmanaged[Stdcall]<XAsyncOperation, XAsyncProviderData*, int>)&Invoke);

            if (result < 0)
            {
                ReleaseContext();
            }

            return result;
        }
        catch
        {
            ReleaseContext();

            return RuntimeServiceResult.Failure;
        }
    }

    private void ReleaseContext()
    {
        var context = Interlocked.Exchange(
            location1: ref _context,
            value: 0);

        if (context != 0)
        {
            GCHandle
                .FromIntPtr(value: context)
                .Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Invoke(
        XAsyncOperation operation,
        XAsyncProviderData* data)
    {
        if (data == null || data->Context == 0)
        {
            return RuntimeServiceResult.InvalidArgument;
        }

        try
        {
            var instance = (LocalUserAddOperation)GCHandle.FromIntPtr(value: data->Context)
                .Target!;

            return instance.Process(
                operation: operation,
                data: data);
        }
        catch
        {
            return RuntimeServiceResult.Failure;
        }
    }

    private int Process(
        XAsyncOperation operation,
        XAsyncProviderData* data)
    {
        switch (operation)
        {
            case XAsyncOperation.Begin:

                return _async.Schedule(
                    asyncBlock: data->Async,
                    delayMilliseconds: 0);

            case XAsyncOperation.DoWork:

                if (Interlocked.CompareExchange(
                        location1: ref _completed,
                        value: 1,
                        comparand: 0)
                    == 0)
                {
                    _users.AddUser();

                    _trace.Write(
                        operation: "UserAddCompleted",
                        details: $"block=0x{(nint)data->Async:X}; localId={_users.Profile.LocalId}; offline=True");

                    _async.Complete(
                        asyncBlock: data->Async,
                        result: RuntimeServiceResult.Success,
                        requiredBufferSize: (nuint)sizeof(nint));
                }

                return RuntimeServiceResult.Success;

            case XAsyncOperation.GetResult:

                if (data->Buffer == 0 || data->BufferSize < (nuint)sizeof(nint))
                {
                    return RuntimeServiceResult.InsufficientBuffer;
                }

                var result = _users.Open(handle: out var handle);

                *(nint*)data->Buffer = handle;

                return result;

            case XAsyncOperation.Cancel:

                if (Interlocked.CompareExchange(
                        location1: ref _completed,
                        value: 1,
                        comparand: 0)
                    == 0)
                {
                    _async.Complete(
                        asyncBlock: data->Async,
                        result: RuntimeServiceResult.Aborted,
                        requiredBufferSize: 0);
                }

                return RuntimeServiceResult.Success;

            case XAsyncOperation.Cleanup:

                ReleaseContext();

                return RuntimeServiceResult.Success;

            default:

                return RuntimeServiceResult.NotImplemented;
        }
    }
}
