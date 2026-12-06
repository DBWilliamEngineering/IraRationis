// /*
//  * @file IdentityCalls.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Services\Users\LocalUserService\IdentityCalls.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace IraRationis.HLE.Runtime.Services.Users.LocalUserService;

internal sealed unsafe partial class LocalUserService
{
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Duplicate(
        nint self,
        nint handle,
        nint* output)
    {
        if (output == null)
        {
            return RuntimeServiceResult.InvalidArgument;
        }

        *output = 0;

        try
        {
            return FromObject(self: self)
                ._users.Duplicate(
                    handle: handle,
                    duplicate: out *output);
        }
        catch
        {
            return RuntimeServiceResult.Failure;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Close(
        nint self,
        nint handle)
    {
        FromObject(self: self)
            ._users.Close(handle: handle);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Compare(
        nint self,
        nint first,
        nint second)
    {
        var users = FromObject(self: self)
            ._users;

        return users.IsValid(handle: first) && users.IsValid(handle: second)
            ? 0
            : first.CompareTo(value: second);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetMaximumUsers(
        nint self,
        uint* output)
    {
        if (output == null)
        {
            return RuntimeServiceResult.InvalidArgument;
        }

        *output = 1;

        return RuntimeServiceResult.Success;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetLocalId(
        nint self,
        nint handle,
        ulong* output)
    {
        var instance = FromObject(self: self);

        return instance.ReadIdentifier(
            handle: handle,
            output: output,
            value: instance._users.Profile.LocalId);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetUserId(
        nint self,
        nint handle,
        ulong* output)
    {
        var instance = FromObject(self: self);

        return instance.ReadIdentifier(
            handle: handle,
            output: output,
            value: instance._users.Profile.UserId);
    }

    private int ReadIdentifier(
        nint handle,
        ulong* output,
        ulong value)
    {
        if (output == null)
        {
            return RuntimeServiceResult.InvalidArgument;
        }

        *output = 0;

        if (!_users.IsValid(handle: handle))
        {
            return RuntimeServiceResult.InvalidHandle;
        }

        *output = value;

        return RuntimeServiceResult.Success;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int FindByLocalId(
        nint self,
        ulong identifier,
        nint* output)
    {
        var instance = FromObject(self: self);

        return instance.FindUser(
            identifier: identifier,
            expected: instance._users.Profile.LocalId,
            output: output);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int FindByUserId(
        nint self,
        ulong identifier,
        nint* output)
    {
        var instance = FromObject(self: self);

        return instance.FindUser(
            identifier: identifier,
            expected: instance._users.Profile.UserId,
            output: output);
    }

    private int FindUser(
        ulong identifier,
        ulong expected,
        nint* output)
    {
        if (output == null)
        {
            return RuntimeServiceResult.InvalidArgument;
        }

        *output = 0;

        if (identifier == 0)
        {
            return RuntimeServiceResult.InvalidArgument;
        }

        try
        {
            return identifier == expected
                ? _users.Open(handle: out *output)
                : RuntimeServiceResult.UserNotFound;
        }
        catch
        {
            return RuntimeServiceResult.Failure;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetIsGuest(
        nint self,
        nint handle,
        byte* output)
    {
        if (output == null)
        {
            return RuntimeServiceResult.InvalidArgument;
        }

        *output = 0;

        return FromObject(self: self)
            ._users.IsValid(handle: handle)
            ? RuntimeServiceResult.Success
            : RuntimeServiceResult.InvalidHandle;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetState(
        nint self,
        nint handle,
        uint* output)
    {
        return FromObject(self: self)
            .ReadProfileValue(
                handle: handle,
                output: output,
                value: 0);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetAgeGroup(
        nint self,
        nint handle,
        uint* output)
    {
        return FromObject(self: self)
            .ReadProfileValue(
                handle: handle,
                output: output,
                value: 3);
    }

    private int ReadProfileValue(
        nint handle,
        uint* output,
        uint value)
    {
        if (output == null)
        {
            return RuntimeServiceResult.InvalidArgument;
        }

        *output = 0;

        if (!_users.IsValid(handle: handle))
        {
            return RuntimeServiceResult.InvalidHandle;
        }

        *output = value;

        return RuntimeServiceResult.Success;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetGamertag(
        nint self,
        nint handle,
        uint component,
        nuint capacity,
        byte* buffer,
        nuint* used)
    {
        return ReadGamertag(
            self: self,
            handle: handle,
            component: component,
            capacity: capacity,
            buffer: buffer,
            used: used);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetLegacyGamertag(
        nint self,
        nint handle,
        nuint capacity,
        byte* buffer,
        nuint* used)
    {
        return ReadGamertag(
            self: self,
            handle: handle,
            component: 0,
            capacity: capacity,
            buffer: buffer,
            used: used);
    }

    private static int ReadGamertag(
        nint self,
        nint handle,
        uint component,
        nuint capacity,
        byte* buffer,
        nuint* used)
    {
        if (used != null)
        {
            *used = 0;
        }

        try
        {
            var instance = FromObject(self: self);

            if (!instance._users.IsValid(handle: handle))
            {
                return RuntimeServiceResult.InvalidHandle;
            }

            if (component > 3)
            {
                return RuntimeServiceResult.InvalidArgument;
            }

            var text = component == 2
                ? string.Empty
                : instance._users.Profile.Gamertag;

            var byteCount = Encoding.UTF8.GetByteCount(s: text);

            if (buffer == null || capacity < (nuint)byteCount + 1)
            {
                return RuntimeServiceResult.InsufficientBuffer;
            }

            Encoding.UTF8.GetBytes(
                chars: text,
                bytes: new Span<byte>(
                    pointer: buffer,
                    length: byteCount));

            buffer[byteCount] = 0;

            if (used != null)
            {
                *used = (nuint)byteCount + 1;
            }

            instance._trace.Write(
                operation: "UserGamertag",
                details: $"component={component}; bytes={byteCount + 1}; offline=True");

            return RuntimeServiceResult.Success;
        }
        catch
        {
            return RuntimeServiceResult.Failure;
        }
    }
}
