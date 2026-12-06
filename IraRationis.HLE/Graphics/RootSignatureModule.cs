// /*
//  * @file RootSignatureModule.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Graphics\RootSignatureModule.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.HLE.Graphics.Models;
using IraRationis.HLE.Runtime.Models;

namespace IraRationis.HLE.Graphics;

public static unsafe partial class RootSignatureModule
{
    private const int InvalidArgument = unchecked((int)0x80070057);

    private const int NotImplemented = unchecked((int)0x80004001);

    public static HleModule Create()
    {
        return new HleModule(
            Name: "d3d12-root-signatures",
            Dlls: ["d3d12_xs.dll"],
            Exports:
            [
                new HleExport(
                    Name: "D3D12ConfigureVirtualMemoryX",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<RootSignatureVirtualMemory*, int>)
                    &ConfigureVirtualMemory),
                new HleExport(
                    Name: "D3D12SerializeRootSignature",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<RootSignatureDescription*, uint, nint*, nint*, int>)
                    &Serialize),
                new HleExport(
                    Name: "D3D12SerializeVersionedRootSignature",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<RootSignatureVersionedDescription*, nint*, nint*, int
                        >)
                    &SerializeVersioned),
                new HleExport(
                    Name: "D3D12CreateRootSignatureDeserializer",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<byte*, nuint, Guid*, nint*, int>)&Deserialize)
            ]);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int ConfigureVirtualMemory(
        RootSignatureVirtualMemory* configuration)
    {
        if (configuration == null)
        {
            return InvalidArgument;
        }

        var information = new RootSignatureSystemInformation();

        GetSystemInfo(information: &information);

        configuration->Lowest = information.MinimumApplicationAddress;

        configuration->Highest = information.MaximumApplicationAddress;

        return 0;
    }

    [LibraryImport(libraryName: "kernel32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial void GetSystemInfo(
        RootSignatureSystemInformation* information);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Serialize(
        RootSignatureDescription* description,
        uint version,
        nint* blob,
        nint* error)
    {
        if (description == null)
        {
            return InvalidArgument;
        }

        var host = *description;

        host.Flags &= 0x00FFFFFF;

        try
        {
            return D3D12SerializeRootSignature(
                description: &host,
                version: version,
                blob: blob,
                error: error);
        }
        catch (DllNotFoundException)
        {
            return NotImplemented;
        }
        catch (EntryPointNotFoundException)
        {
            return NotImplemented;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int SerializeVersioned(
        RootSignatureVersionedDescription* description,
        nint* blob,
        nint* error)
    {
        if (description == null)
        {
            return InvalidArgument;
        }

        var host = *description;

        host.Description.Flags &= 0x00FFFFFF;

        try
        {
            return D3D12SerializeVersionedRootSignature(
                description: &host,
                blob: blob,
                error: error);
        }
        catch (DllNotFoundException)
        {
            return NotImplemented;
        }
        catch (EntryPointNotFoundException)
        {
            return NotImplemented;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Deserialize(
        byte* blob,
        nuint size,
        Guid* iid,
        nint* output)
    {
        if (blob == null || output == null)
        {
            return InvalidArgument;
        }

        try
        {
            return D3D12CreateRootSignatureDeserializer(
                blob: blob,
                size: size,
                iid: iid,
                output: output);
        }
        catch (DllNotFoundException)
        {
            return NotImplemented;
        }
        catch (EntryPointNotFoundException)
        {
            return NotImplemented;
        }
    }

    [LibraryImport(libraryName: "d3d12.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int D3D12SerializeRootSignature(
        RootSignatureDescription* description,
        uint version,
        nint* blob,
        nint* error);

    [LibraryImport(libraryName: "d3d12.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int D3D12SerializeVersionedRootSignature(
        RootSignatureVersionedDescription* description,
        nint* blob,
        nint* error);

    [LibraryImport(libraryName: "d3d12.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int D3D12CreateRootSignatureDeserializer(
        byte* blob,
        nuint size,
        Guid* iid,
        nint* output);
}
