// /*
//  * @file InstructionProbeAllocation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Diagnostics\Instructions\InstructionProbeAllocation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.ComponentModel;
using System.Runtime.InteropServices;

namespace IraRationis.Cli.Diagnostics.Instructions;

internal sealed class InstructionProbeAllocation : IDisposable
{
    internal InstructionProbeAllocation(
        nuint size,
        bool commit = true)
    {
        var allocationType = InstructionProbeNativeMethods.Reserve
            | (commit
                ? InstructionProbeNativeMethods.Commit
                : 0U);

        var address = InstructionProbeNativeMethods.VirtualAlloc(
            address: 0,
            size: size,
            allocationType: allocationType,
            protection: InstructionProbeNativeMethods.ReadWrite);

        if (address == 0)
        {
            throw new Win32Exception(
                error: Marshal.GetLastPInvokeError(),
                message: "Cannot allocate instruction probe memory.");
        }

        Address = (nuint)address;
    }

    internal nuint Address
    {
        get;

        private set;
    }

    public void Dispose()
    {
        if (Address == 0)
        {
            return;
        }

        if (InstructionProbeNativeMethods.VirtualFree(
                address: (nint)Address,
                size: 0,
                freeType: InstructionProbeNativeMethods.Release)
            == 0)
        {
            throw new Win32Exception(
                error: Marshal.GetLastPInvokeError(),
                message: "Cannot release instruction probe memory.");
        }

        Address = 0;
    }
}
