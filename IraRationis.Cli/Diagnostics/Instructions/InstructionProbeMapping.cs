// /*
//  * @file InstructionProbeMapping.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Diagnostics\Instructions\InstructionProbeMapping.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace IraRationis.Cli.Diagnostics.Instructions;

internal sealed class InstructionProbeMapping : IDisposable
{
    private readonly SafeFileHandle _section;

    private readonly nuint _size;

    private readonly List<nint> _views = [];

    internal InstructionProbeMapping(
        nuint size)
    {
        var section = InstructionProbeNativeMethods.CreateFileMappingW(
            file: -1,
            attributes: 0,
            protection: InstructionProbeNativeMethods.ReadWrite,
            sizeHigh: (uint)((ulong)size >> 32),
            sizeLow: (uint)size,
            name: null);

        if (section == 0)
        {
            throw new Win32Exception(
                error: Marshal.GetLastPInvokeError(),
                message: "Cannot create instruction probe section.");
        }

        _section = new SafeFileHandle(
            preexistingHandle: section,
            ownsHandle: true);

        _size = size;
    }

    public void Dispose()
    {
        var firstError = 0;

        foreach (var view in _views)
        {
            if (InstructionProbeNativeMethods.UnmapViewOfFile(address: view) == 0 && firstError == 0)
            {
                firstError = Marshal.GetLastPInvokeError();
            }
        }

        _views.Clear();
        _section.Dispose();

        if (firstError != 0)
        {
            throw new Win32Exception(
                error: firstError,
                message: "Cannot unmap instruction probe section.");
        }
    }

    internal nuint Map(
        uint access)
    {
        var view = InstructionProbeNativeMethods.MapViewOfFile(
            mapping: _section.DangerousGetHandle(),
            access: access,
            offsetHigh: 0,
            offsetLow: 0,
            size: _size);

        GC.KeepAlive(obj: _section);

        if (view == 0)
        {
            throw new Win32Exception(
                error: Marshal.GetLastPInvokeError(),
                message: "Cannot map instruction probe section.");
        }

        try
        {
            _views.Add(item: view);
        }
        catch
        {
            _ = InstructionProbeNativeMethods.UnmapViewOfFile(address: view);

            throw;
        }

        return (nuint)view;
    }
}
