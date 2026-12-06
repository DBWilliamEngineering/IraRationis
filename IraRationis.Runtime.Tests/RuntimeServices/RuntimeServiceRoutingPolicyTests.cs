// /*
//  * @file RuntimeServiceRoutingPolicyTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\RuntimeServices\RuntimeServiceRoutingPolicyTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.HLE.Runtime.Services;
using IraRationis.HLE.Runtime.Services.Users.LocalUserService;

namespace IraRationis.Runtime.Tests.RuntimeServices;

internal static unsafe class RuntimeServiceRoutingPolicyTests
{
    internal static void Run()
    {
        Require(
            condition: RuntimeServiceRoutingPolicy.AllowsHost(
                provider: RuntimeServiceRoutingPolicy.AsyncProvider,
                requestedInterface: RuntimeServiceRoutingPolicy.AsyncProvider),
            contract: "Host async is explicitly allowed.");

        Require(
            condition: !RuntimeServiceRoutingPolicy.AllowsHost(
                provider: RuntimeServiceRoutingPolicy.AsyncProvider,
                requestedInterface: Guid.Empty),
            contract: "A known provider does not authorize an unknown interface.");

        Require(
            condition: !RuntimeServiceRoutingPolicy.AllowsHost(
                provider: LocalUserService.Provider,
                requestedInterface: LocalUserService.Provider),
            contract: "Local users never route to the host user service.");

        Require(
            condition: !RuntimeServiceRoutingPolicy.AllowsHost(
                provider: new Guid(g: "704c3f58-e629-4cc2-b197-30511b996fe2"),
                requestedInterface: new Guid(g: "1bfff3af-f14a-40a3-8e35-9ada906593f9")),
            contract: "Host saves cannot receive local user handles.");

        Require(
            condition: !RuntimeServiceRoutingPolicy.AllowsHost(
                provider: new Guid(g: "0dd112ac-7c24-448c-b92b-3960fb5bd30c"),
                requestedInterface: new Guid(g: "b09d803c-2414-4a05-82c6-66dfdc9e9a44")),
            contract: "Host store cannot receive local user handles.");

        Require(
            condition: !RuntimeServiceRoutingPolicy.AllowsHost(
                provider: TitleRuntimeService.Provider,
                requestedInterface: TitleRuntimeService.Interface),
            contract: "The title service with a user-taking launch method stays local.");

        Require(
            condition: !RuntimeServiceRoutingPolicy.AllowsHost(
                provider: Guid.Empty,
                requestedInterface: Guid.Empty),
            contract: "Unknown providers are rejected.");

        var service = new TitleRuntimeService(
            titleId: 0x1234ABCD,
            trace: new RuntimeServiceTrace(writer: TextWriter.Null));

        Require(
            condition: !service.TryQuery(
                requested: Guid.Empty,
                address: out var unknown)
            && unknown == 0,
            contract: "Unknown title interfaces are rejected.");

        Require(
            condition: service.TryQuery(
                requested: TitleRuntimeService.Interface,
                address: out var address),
            contract: "The verified title interface is available.");

        var methods = *(nint**)address;
        uint titleId = 0;
        var getTitleId = (delegate* unmanaged[Stdcall]<nint, uint*, int>)methods[3];

        Require(
            condition: getTitleId(
                address,
                &titleId)
            == 0
            && titleId == 0x1234ABCD,
            contract: "Guest title identity is preserved.");

        Require(
            condition: getTitleId(
                address,
                null)
            == RuntimeServiceResult.InvalidArgument,
            contract: "Title output is required.");

        var requested = Guid.Empty;
        nint result = 123;

        Require(
            condition: ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)methods[0])(
                address,
                &requested,
                &result)
            == RuntimeServiceResult.NoInterface
            && result == 0,
            contract: "Unknown COM interfaces clear their outputs.");

        ((delegate* unmanaged[Stdcall]<nint, uint>)methods[2])(address);

        Console.WriteLine(value: "Runtime service routing and local title identity contracts passed.");
    }

    private static void Require(
        bool condition,
        string contract)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: contract);
        }
    }
}
