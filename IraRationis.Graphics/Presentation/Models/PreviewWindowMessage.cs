// /*
//  * @file PreviewWindowMessage.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Presentation\Models\PreviewWindowMessage.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Presentation.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct PreviewWindowMessage
{
    public nint Window;

    public uint Message;

    public nuint WParam;

    public nint LParam;

    public uint Time;

    public int X, Y;

    public uint Private;
}
