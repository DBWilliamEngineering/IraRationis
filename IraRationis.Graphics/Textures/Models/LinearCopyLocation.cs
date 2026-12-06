// /*
//  * @file LinearCopyLocation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\Models\LinearCopyLocation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Textures.Models;

[StructLayout(
    layoutKind: LayoutKind.Explicit,
    Size = 48)]
internal struct LinearCopyLocation
{
    [FieldOffset(offset: 0)] public nint Resource;

    [FieldOffset(offset: 8)] public uint Kind;

    [FieldOffset(offset: 16)] public uint SubresourceIndex;

    [FieldOffset(offset: 16)] public ulong Offset;

    [FieldOffset(offset: 24)] public uint Format;

    [FieldOffset(offset: 28)] public uint Width;

    [FieldOffset(offset: 32)] public uint Height;

    [FieldOffset(offset: 36)] public uint Depth;

    [FieldOffset(offset: 40)] public uint Pitch;
}
