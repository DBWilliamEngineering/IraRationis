// /*
//  * @file ConstantDescriptor.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Descriptors\Models\ConstantDescriptor.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Descriptors.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct ConstantDescriptor
{
    public uint Tag;

    public uint Size;

    public ulong Address;
}
