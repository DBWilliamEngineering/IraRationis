// /*
//  * @file QueryHeapObject.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Queries\Models\QueryHeapObject.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;
using IraRationis.Graphics.Device.Models;

namespace IraRationis.Graphics.Queries.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct QueryHeapObject
{
    public GraphicsObjectHeader Header;

    public QueryHeapDescription Description;
}
