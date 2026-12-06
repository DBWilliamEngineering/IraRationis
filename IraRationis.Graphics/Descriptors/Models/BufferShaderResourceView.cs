// /*
//  * @file BufferShaderResourceView.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Descriptors\Models\BufferShaderResourceView.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Descriptors.Models;

[StructLayout(
    layoutKind: LayoutKind.Explicit,
    Size = 40)]
internal struct BufferShaderResourceView
{
    [FieldOffset(offset: 0)] public uint Format;

    [FieldOffset(offset: 4)] public uint Dimension;

    [FieldOffset(offset: 8)] public uint Mapping;

    [FieldOffset(offset: 16)] public ulong FirstElement;

    [FieldOffset(offset: 24)] public uint Elements;
}
