// /*
//  * @file DescriptorMemoryInformation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Descriptors\Models\DescriptorMemoryInformation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Descriptors.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct DescriptorMemoryInformation
{
    public nuint BaseAddress;

    public nuint AllocationBase;

    public uint AllocationProtect;

    public ushort PartitionId;

    public nuint RegionSize;

    public uint State;

    public uint Protect;

    public uint Type;
}
