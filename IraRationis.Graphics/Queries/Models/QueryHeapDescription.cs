// /*
//  * @file QueryHeapDescription.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Queries\Models\QueryHeapDescription.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Queries.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct QueryHeapDescription
{
    public uint Kind;

    public uint Count;

    public uint Nodes;
}
