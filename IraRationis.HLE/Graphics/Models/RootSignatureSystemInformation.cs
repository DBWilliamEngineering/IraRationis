// /*
//  * @file RootSignatureSystemInformation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Graphics\Models\RootSignatureSystemInformation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Graphics.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct RootSignatureSystemInformation
{
    public uint ProcessorArchitecture;

    public uint PageSize;

    public nuint MinimumApplicationAddress;

    public nuint MaximumApplicationAddress;

    public nuint ActiveProcessorMask;

    public uint NumberOfProcessors;

    public uint ProcessorType;

    public uint AllocationGranularity;

    public ushort ProcessorLevel;

    public ushort ProcessorRevision;
}
