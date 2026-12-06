// /*
//  * @file TextureCopyLocation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Media\Models\TextureCopyLocation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.Media.Models;

[StructLayout(
    layoutKind: LayoutKind.Explicit,
    Size = 48)]
internal struct TextureCopyLocation
{
    [FieldOffset(offset: 0)] public nint Resource;

    [FieldOffset(offset: 8)] public uint Type;

    [FieldOffset(offset: 16)] public D3D12_PLACED_SUBRESOURCE_FOOTPRINT Footprint;

    [FieldOffset(offset: 16)] public uint Subresource;
}
