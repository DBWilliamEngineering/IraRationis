// /*
//  * @file RootSignatureVirtualMemory.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Graphics\Models\RootSignatureVirtualMemory.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Graphics.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct RootSignatureVirtualMemory
{
    public uint Flags;

    public uint PageTablePages;

    public uint PreservedBytes;

    public ulong Lowest;

    public ulong Highest;
}
