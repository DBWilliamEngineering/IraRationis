// /*
//  * @file VideoWindowClass.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Presentation\Models\VideoWindowClass.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Media.Presentation.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct VideoWindowClass
{
    public uint Style;

    public nint Procedure;

    public int ClassExtra, WindowExtra;

    public nint Instance, Icon, Cursor, Background, MenuName, ClassName;
}
