// /*
//  * @file CommandSignatureObject.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Commands\Models\CommandSignatureObject.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Runtime.InteropServices;
using IraRationis.Graphics.Device.Models;

namespace IraRationis.Graphics.Commands.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct CommandSignatureObject
{
    public GraphicsObjectHeader Header;

    public uint Stride;

    public uint Count;

    public uint Nodes;

    public nint Root;
}
