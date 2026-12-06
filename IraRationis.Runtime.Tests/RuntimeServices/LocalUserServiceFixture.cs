// /*
//  * @file LocalUserServiceFixture.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\RuntimeServices\LocalUserServiceFixture.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.HLE.Runtime.Services;
using IraRationis.HLE.Runtime.Services.Async;
using IraRationis.HLE.Runtime.Services.Async.Models;
using IraRationis.HLE.Runtime.Services.Users.LocalUserService;
using IraRationis.HLE.Runtime.Services.Users.Models;

namespace IraRationis.Runtime.Tests.RuntimeServices;

internal sealed unsafe class LocalUserServiceFixture : IDisposable
{
    internal static readonly LocalUserProfile Profile = new(
        LocalId: 0xFEDCBA9876543210UL,
        UserId: 0x9123456789ABCDEFUL,
        Gamertag: "Damon William William");

    internal LocalUserServiceFixture()
    {
        Host = new AuthoredRuntimeAsyncHost();
        Async = new HostRuntimeAsyncService(interfaceObject: Host.Address);

        Service = new LocalUserService(
            asyncService: Async,
            profile: Profile,
            trace: new RuntimeServiceTrace(writer: TextWriter.Null));

        if (!Service.TryQuery(
                requested: LocalUserService.Provider,
                address: out var userInterface)
            || !Service.TryQuery(
                requested: LocalUserService.GamertagInterface,
                address: out var gamertagInterface))
        {
            throw new InvalidOperationException(
                message: "The authored user service did not expose its known interfaces.");
        }

        UserInterface = userInterface;
        GamertagInterface = gamertagInterface;
        AuthoredLocalUserCallbacks.Reset();
    }

    internal AuthoredRuntimeAsyncHost Host
    {
        get;
    }

    internal HostRuntimeAsyncService Async
    {
        get;
    }

    internal LocalUserService Service
    {
        get;
    }

    internal nint UserInterface
    {
        get;
    }

    internal nint GamertagInterface
    {
        get;
    }

    public void Dispose()
    {
        Host.CancelPending();

        ((delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)UserInterface)[2])(UserInterface);
        ((delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)GamertagInterface)[2])(GamertagInterface);

        Async.Dispose();
        Host.Dispose();
    }

    internal nint Method(
        int offset)
    {
        return (*(nint**)UserInterface)[offset / sizeof(nint)];
    }

    internal int Add(
        XAsyncBlock* block,
        uint options = 0)
    {
        return ((delegate* unmanaged[Stdcall]<nint, uint, XAsyncBlock*, int>)Method(offset: 0x38))(
            UserInterface,
            options,
            block);
    }

    internal int TakeResult(
        XAsyncBlock* block,
        nint* handle)
    {
        return ((delegate* unmanaged[Stdcall]<nint, XAsyncBlock*, nint*, int>)Method(offset: 0x40))(
            UserInterface,
            block,
            handle);
    }

    internal void Close(
        nint handle)
    {
        ((delegate* unmanaged[Stdcall]<nint, nint, void>)Method(offset: 0x20))(
            UserInterface,
            handle);
    }
}
