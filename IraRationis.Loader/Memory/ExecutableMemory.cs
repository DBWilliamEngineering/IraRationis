// /*
//  * @file ExecutableMemory.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Memory\ExecutableMemory.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.ComponentModel;
using System.Runtime.InteropServices;

namespace IraRationis.Loader.Memory;

internal static unsafe class ExecutableMemory
{
    internal static nint Allocate(
        nuint size,
        nint hint = 0)
    {
        var address = WindowsNative.VirtualAlloc(
            address: hint,
            size: size,
            type: WindowsNative.CommitReserve,
            protection: WindowsNative.ReadWrite);

        if (address == 0)
        {
            throw new Win32Exception(
                error: Marshal.GetLastPInvokeError(),
                message: "VirtualAlloc failed.");
        }

        return address;
    }

    internal static void Seal(
        nint address,
        nuint size)
    {
        var oldProtection = 0U;

        WindowsNative.Check(
            result: WindowsNative.VirtualProtect(
                address: address,
                size: size,
                protection: WindowsNative.ExecuteRead,
                previous: &oldProtection),
            operation: "Seal executable memory");

        WindowsNative.Check(
            result: WindowsNative.FlushInstructionCache(
                process: WindowsNative.GetCurrentProcess(),
                address: address,
                size: size),
            operation: "Flush instruction cache");
    }

    internal static void Write(
        nint address,
        ReadOnlySpan<byte> data,
        bool executable)
    {
        var previous = 0U;

        var protection = executable
            ? WindowsNative.ExecuteReadWrite
            : WindowsNative.ReadWrite;

        WindowsNative.Check(
            result: WindowsNative.VirtualProtect(
                address: address,
                size: (nuint)data.Length,
                protection: protection,
                previous: &previous),
            operation: "Change memory protection");

        try
        {
            data.CopyTo(
                destination: new Span<byte>(
                    pointer: (void*)address,
                    length: data.Length));
        }
        finally
        {
            var ignored = 0U;

            WindowsNative.Check(
                result: WindowsNative.VirtualProtect(
                    address: address,
                    size: (nuint)data.Length,
                    protection: previous,
                    previous: &ignored),
                operation: "Restore memory protection");
        }

        if (executable)
        {
            WindowsNative.Check(
                result: WindowsNative.FlushInstructionCache(
                    process: WindowsNative.GetCurrentProcess(),
                    address: address,
                    size: (nuint)data.Length),
                operation: "Flush instruction cache");
        }
    }
}
