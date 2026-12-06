// /*
//  * @file AuthoredRuntimeAsyncOperation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\RuntimeServices\Models\AuthoredRuntimeAsyncOperation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.HLE.Runtime.Services;

namespace IraRationis.Runtime.Tests.RuntimeServices.Models;

internal sealed class AuthoredRuntimeAsyncOperation
{
    internal required nint Block
    {
        get;

        init;
    }

    internal required nint Context
    {
        get;

        init;
    }

    internal required nint Identity
    {
        get;

        init;
    }

    internal required nint Provider
    {
        get;

        init;
    }

    internal required nint CompletionCallback
    {
        get;

        init;
    }

    internal int Status
    {
        get;

        set;
    } = RuntimeServiceResult.Pending;

    internal nuint ResultSize
    {
        get;

        set;
    }

    internal bool CleanupDelivered
    {
        get;

        set;
    }

    internal bool CompletionDelivered
    {
        get;

        set;
    }

    internal bool ResultTaken
    {
        get;

        set;
    }
}
