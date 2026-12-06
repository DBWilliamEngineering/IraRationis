// /*
//  * @file ImportThunks.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Imports\ImportThunks.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.Loader.Imports.Models;
using IraRationis.Loader.Memory;

namespace IraRationis.Loader.Imports;

internal sealed unsafe class ImportThunks
{
    private const int ThunkSize = 32;

    private readonly nint _address;

    private readonly nuint _size;

    private int _used;

    internal ImportThunks(
        int count)
    {
        _size = (nuint)checked((Math.Max(
                    val1: 1,
                    val2: count)
                * ThunkSize
                + 4095)
            & ~4095);

        _address = ExecutableMemory.Allocate(size: _size);
    }

    internal nuint Emit(
        MissingImport import,
        UnimplementedPolicy policy)
    {
        if ((nuint)(_used + ThunkSize) > _size)
        {
            throw new InvalidOperationException(message: "Import thunk block is full.");
        }

        // Handles and executable blocks intentionally live until process exit.
        var handle = GCHandle.Alloc(
            value: new ImportThunksSite(
                import: import,
                policy: policy));

        var code = new Span<byte>(
            pointer: (void*)(_address + _used),
            length: ThunkSize);

        code.Fill(value: 0xCC);

        code[index: 0] = 0x48;

        code[index: 1] = 0xB9;

        BinaryPrimitives.WriteUInt64LittleEndian(
            destination: code[2..],
            value: (nuint)GCHandle.ToIntPtr(value: handle));

        code[index: 10] = 0x48;

        code[index: 11] = 0xB8;

        BinaryPrimitives.WriteUInt64LittleEndian(
            destination: code[12..],
            value: (nuint)(delegate* unmanaged[Stdcall]<nint, ulong>)&OnMissing);

        code[index: 20] = 0xFF;

        code[index: 21] = 0xE0;

        var address = (nuint)(_address + _used);

        _used += ThunkSize;

        return address;
    }

    internal void Seal()
    {
        ExecutableMemory.Seal(
            address: _address,
            size: _size);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static ulong OnMissing(
        nint handle)
    {
        try
        {
            var site = (ImportThunksSite)GCHandle.FromIntPtr(value: handle)
                .Target!;

            var calls = Interlocked.Increment(location: ref site.Calls);
            var message = $"Unimplemented import: {site.Import.Dll}!{site.Import.Symbol}";

            if (site.Policy == UnimplementedPolicy.Trap)
            {
                Console.Error.WriteLine(value: message);

                Environment.FailFast(message: message);
            }

            if (calls == 1)
            {
                Console.Error.WriteLine(value: $"{message}; returning zero (unsafe bring-up mode).");
            }
        }
        catch (Exception exception)
        {
            Environment.FailFast(
                message: "Import thunk failed.",
                exception: exception);
        }

        return 0;
    }
}
