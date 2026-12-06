// /*
//  * @file RuntimeServiceObject.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Services\RuntimeServiceObject.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.HLE.Runtime.Services.Models;

namespace IraRationis.HLE.Runtime.Services;

internal sealed unsafe class RuntimeServiceObject
{
    internal static readonly Guid UnknownInterface = new(g: "00000000-0000-0000-c000-000000000046");

    private readonly HashSet<Guid> _interfaces;

    private readonly object _owner;

    private readonly Func<Guid, nint>? _resolveInterface;

    private int _references = 1;

    internal RuntimeServiceObject(
        object owner,
        ReadOnlySpan<nint> methods,
        params Guid[] interfaces)
        : this(
            owner: owner,
            methods: methods,
            resolveInterface: null,
            interfaces: interfaces)
    {
    }

    internal RuntimeServiceObject(
        object owner,
        ReadOnlySpan<nint> methods,
        Func<Guid, nint>? resolveInterface,
        params Guid[] interfaces)
    {
        ArgumentNullException.ThrowIfNull(argument: owner);

        if (methods.Length < 3
            || methods[3..]
                .Contains(value: 0))
        {
            throw new ArgumentException(
                message: "Every service method must have an explicit ABI target.",
                paramName: nameof(methods));
        }

        _owner = owner;
        _resolveInterface = resolveInterface;
        _interfaces = [UnknownInterface, .. interfaces];

        var table = (nint*)NativeMemory.Alloc(byteCount: (nuint)(methods.Length * sizeof(nint)));

        var header = (RuntimeServiceObjectHeader*)NativeMemory.Alloc(
            byteCount: (nuint)sizeof(RuntimeServiceObjectHeader));

        methods.CopyTo(
            destination: new Span<nint>(
                pointer: table,
                length: methods.Length));

        table[0] = (nint)(delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)&QueryInterface;
        table[1] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&AddReference;
        table[2] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&ReleaseReference;

        header->Table = (nint)table;
        header->Owner = GCHandle.ToIntPtr(value: GCHandle.Alloc(value: this));

        Address = (nint)header;
    }

    internal nint Address
    {
        get;
    }

    internal nint Retain()
    {
        Interlocked.Increment(location: ref _references);

        return Address;
    }

    internal static T Owner<T>(
        nint address) where T : class
    {
        return (T)FromAddress(address: address)
            ._owner;
    }

    private static RuntimeServiceObject FromAddress(
        nint address)
    {
        return (RuntimeServiceObject)GCHandle.FromIntPtr(value: ((RuntimeServiceObjectHeader*)address)->Owner)
            .Target!;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int QueryInterface(
        nint self,
        Guid* requested,
        nint* output)
    {
        if (output == null)
        {
            return RuntimeServiceResult.InvalidArgument;
        }

        *output = 0;

        if (requested == null)
        {
            return RuntimeServiceResult.InvalidArgument;
        }

        try
        {
            var instance = FromAddress(address: self);

            if (instance._resolveInterface is not null)
            {
                *output = instance._resolveInterface(arg: *requested);

                return *output != 0
                    ? RuntimeServiceResult.Success
                    : RuntimeServiceResult.NoInterface;
            }

            if (!instance._interfaces.Contains(item: *requested))
            {
                return RuntimeServiceResult.NoInterface;
            }

            *output = instance.Retain();

            return RuntimeServiceResult.Success;
        }
        catch
        {
            return RuntimeServiceResult.Failure;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint AddReference(
        nint self)
    {
        return (uint)Interlocked.Increment(
            location: ref FromAddress(address: self)
                ._references);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint ReleaseReference(
        nint self)
    {
        var instance = FromAddress(address: self);

        // One process-lifetime reference keeps cached guest service pointers and queued callbacks valid.
        for (;;)
        {
            var references = Volatile.Read(location: ref instance._references);

            if (references <= 1)
            {
                return 1;
            }

            if (Interlocked.CompareExchange(
                    location1: ref instance._references,
                    value: references - 1,
                    comparand: references)
                == references)
            {
                return (uint)(references - 1);
            }
        }
    }
}
