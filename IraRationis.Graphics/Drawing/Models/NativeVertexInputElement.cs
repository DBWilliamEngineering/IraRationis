// /*
//  * @file NativeVertexInputElement.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\NativeVertexInputElement.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Drawing.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct NativeVertexInputElement
{
    public nint Name;

    public uint Index;

    public uint Format;

    public uint Slot;

    public uint Offset;

    public uint Class;

    public uint Step;
}
