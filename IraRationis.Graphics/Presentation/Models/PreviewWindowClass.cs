// /*
//  * @file PreviewWindowClass.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Presentation\Models\PreviewWindowClass.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Presentation.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct PreviewWindowClass
{
    public uint Size, Style;

    public nint Procedure;

    public int ClassExtra, WindowExtra;

    public nint Instance, Icon, Cursor, Background, MenuName, ClassName, SmallIcon;
}
