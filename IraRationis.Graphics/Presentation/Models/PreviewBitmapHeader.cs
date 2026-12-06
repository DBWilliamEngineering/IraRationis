// /*
//  * @file PreviewBitmapHeader.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Presentation\Models\PreviewBitmapHeader.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Presentation.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct PreviewBitmapHeader
{
    public uint Size;

    public int Width, Height;

    public ushort Planes, Bits;

    public uint Compression, ImageBytes;

    public int XPerMeter, YPerMeter;

    public uint ColorsUsed, Important;
}
