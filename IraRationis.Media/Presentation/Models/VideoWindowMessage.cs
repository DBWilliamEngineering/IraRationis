// /*
//  * @file VideoWindowMessage.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Presentation\Models\VideoWindowMessage.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Media.Presentation.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct VideoWindowMessage
{
    public nint Hwnd;

    public uint Message;

    public nuint WParam;

    public nint LParam;

    public uint Time;

    public int X, Y;

    public uint Private;
}
