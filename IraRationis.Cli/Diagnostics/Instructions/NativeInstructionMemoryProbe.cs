// /*
//  * @file NativeInstructionMemoryProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Diagnostics\Instructions\NativeInstructionMemoryProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.ComponentModel;
using System.Runtime.InteropServices;
using IraRationis.Loader.Instructions.Models;

namespace IraRationis.Cli.Diagnostics.Instructions;

internal sealed unsafe class NativeInstructionMemoryProbe
{
    private readonly delegate* unmanaged[Stdcall]<nuint, uint, WritableCacheLineProbeResult*, uint> _clear;

    internal NativeInstructionMemoryProbe()
    {
        var path = Path.Combine(
            path1: AppContext.BaseDirectory,
            path2: "irx-native.dll");

        var module = NativeLibrary.Load(libraryPath: path);

        if (!NativeLibrary.TryGetExport(
                handle: module,
                name: "IrxProbeClearCacheLine",
                address: out var address))
        {
            throw new EntryPointNotFoundException(
                message:
                $"Native instruction probe is outdated: {path} does not export IrxProbeClearCacheLine. Rebuild and publish the managed and native components together.");
        }

        _clear = (delegate* unmanaged[Stdcall]<nuint, uint, WritableCacheLineProbeResult*, uint>)address;
    }

    internal WritableCacheLineProbeResult Clear(
        nuint address,
        bool residentPageQueries)
    {
        var result = new WritableCacheLineProbeResult { Size = (uint)sizeof(WritableCacheLineProbeResult) };

        var error = _clear(
            address,
            residentPageQueries
                ? 1U
                : 0U,
            &result);

        if (error != 0)
        {
            throw new Win32Exception(
                error: (int)error,
                message: "Native cache-line probe rejected its arguments.");
        }

        return result;
    }
}
