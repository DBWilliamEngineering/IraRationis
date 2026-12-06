// /*
//  * @file VideoBitmapHeader.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Presentation\Models\VideoBitmapHeader.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Media.Presentation.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct VideoBitmapHeader
{
    public uint Size;

    public int Width, Height;

    public ushort Planes, BitCount;

    public uint Compression, ImageSize;

    public int XPels, YPels;

    public uint ColorsUsed, Important;
}
