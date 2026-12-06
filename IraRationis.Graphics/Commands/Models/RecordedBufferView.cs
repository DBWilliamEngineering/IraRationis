// /*
//  * @file RecordedBufferView.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Commands\Models\RecordedBufferView.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Commands.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct RecordedBufferView
{
    public ulong Address;

    public uint Size;

    public uint FormatOrStride;
}
