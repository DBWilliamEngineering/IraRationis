// /*
//  * @file AdapterDescription.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Presentation\Models\AdapterDescription.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Presentation.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal unsafe struct AdapterDescription
{
    public fixed char Name[128];

    public uint Vendor;

    public uint Device;

    public uint Subsystem;

    public uint Revision;

    public nuint DedicatedVideoMemory;

    public nuint DedicatedSystemMemory;

    public nuint SharedSystemMemory;

    public uint LuidLow;

    public int LuidHigh;
}
