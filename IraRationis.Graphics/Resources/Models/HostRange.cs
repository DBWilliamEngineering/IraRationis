// /*
//  * @file HostRange.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\Models\HostRange.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Resources.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct HostRange
{
    public nuint Begin;

    public nuint End;
}
