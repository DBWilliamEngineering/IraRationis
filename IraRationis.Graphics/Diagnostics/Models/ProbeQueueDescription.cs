// /*
//  * @file ProbeQueueDescription.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Diagnostics\Models\ProbeQueueDescription.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Diagnostics.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct ProbeQueueDescription
{
    public uint Kind;

    public int Priority;

    public uint Flags;

    public uint Nodes;
}
