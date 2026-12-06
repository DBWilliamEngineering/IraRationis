// /*
//  * @file CopyFootprint.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\Models\CopyFootprint.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Resources.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct CopyFootprint
{
    public ulong Offset;

    public uint Format;

    public uint Width;

    public uint Height;

    public uint Depth;

    public uint RowPitch;
}
