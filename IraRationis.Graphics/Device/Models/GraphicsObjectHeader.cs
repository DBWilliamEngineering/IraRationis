// /*
//  * @file GraphicsObjectHeader.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Device\Models\GraphicsObjectHeader.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Device.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct GraphicsObjectHeader
{
    public nint Table;

    public uint Bits;

    public int References;
}
