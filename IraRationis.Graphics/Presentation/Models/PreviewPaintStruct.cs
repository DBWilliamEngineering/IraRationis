// /*
//  * @file PreviewPaintStruct.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Presentation\Models\PreviewPaintStruct.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Presentation.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal unsafe struct PreviewPaintStruct
{
    public nint Dc;

    public int Erase;

    public PreviewWindowRect Paint;

    public int Restore, IncrementalUpdate;

    public fixed byte Reserved[32];
}
