// /*
//  * @file Handle.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Presentation\WindowsVideoWindow\Handle.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Media.Presentation.WindowsVideoWindow;

internal sealed partial class WindowsVideoWindow
{
    internal nint Handle
    {
        get
        {
            return _window;
        }
    }
}
