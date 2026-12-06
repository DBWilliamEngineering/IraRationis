// /*
//  * @file WindowsNativeMemoryInformation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Memory\Models\WindowsNativeMemoryInformation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Loader.Memory.Models;

[StructLayout(
    layoutKind: LayoutKind.Explicit,
    Size = 48)]
internal struct WindowsNativeMemoryInformation
{
    [FieldOffset(offset: 0)] public nuint BaseAddress;

    [FieldOffset(offset: 24)] public nuint RegionSize;

    [FieldOffset(offset: 32)] public uint State;

    [FieldOffset(offset: 36)] public uint Protect;
}
