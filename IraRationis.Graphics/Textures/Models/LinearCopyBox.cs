// /*
//  * @file LinearCopyBox.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\Models\LinearCopyBox.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Textures.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct LinearCopyBox
{
    public uint Left;

    public uint Top;

    public uint Front;

    public uint Right;

    public uint Bottom;

    public uint Back;
}
