// /*
//  * @file CommandSignatureDescription.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Commands\Models\CommandSignatureDescription.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Commands.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal unsafe struct CommandSignatureDescription
{
    public uint Stride;

    public uint Count;

    public uint* Arguments;

    public uint Nodes;
}
