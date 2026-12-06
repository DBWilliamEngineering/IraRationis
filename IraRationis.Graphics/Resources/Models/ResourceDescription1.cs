// /*
//  * @file ResourceDescription1.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\Models\ResourceDescription1.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Resources.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct ResourceDescription1
{
    public ResourceDescription Description;

    public uint RegionWidth;

    public uint RegionHeight;

    public uint RegionDepth;
}
