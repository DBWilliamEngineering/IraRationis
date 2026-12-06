// /*
//  * @file HostTransition.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\Models\HostTransition.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Resources.Models;

[StructLayout(
    layoutKind: LayoutKind.Explicit,
    Size = 32)]
internal struct HostTransition
{
    [FieldOffset(offset: 0)] public uint Type;

    [FieldOffset(offset: 4)] public uint Flags;

    [FieldOffset(offset: 8)] public nint Resource;

    [FieldOffset(offset: 16)] public uint Subresource;

    [FieldOffset(offset: 20)] public uint Before;

    [FieldOffset(offset: 24)] public uint After;
}
