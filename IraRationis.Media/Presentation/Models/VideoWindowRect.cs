// /*
//  * @file VideoWindowRect.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Presentation\Models\VideoWindowRect.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Media.Presentation.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct VideoWindowRect
{
    public int Left, Top, Right, Bottom;
}
