// /*
//  * @file PageMappingRange.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\Models\PageMappingRange.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Resources.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct PageMappingRange
{
    public uint Kind;

    public uint Start;

    public uint Count;
}
