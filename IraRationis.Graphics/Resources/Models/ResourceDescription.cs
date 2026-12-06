// /*
//  * @file ResourceDescription.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\Models\ResourceDescription.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Resources.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct ResourceDescription
{
    public uint Dimension;

    public ulong Alignment;

    public ulong Width;

    public uint Height;

    public ushort DepthOrArraySize;

    public ushort MipLevels;

    public uint Format;

    public uint SampleCount;

    public uint SampleQuality;

    public uint Layout;

    public uint Flags;
}
