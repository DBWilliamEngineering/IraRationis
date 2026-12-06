// /*
//  * @file DescriptorHeapObject.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Descriptors\Models\DescriptorHeapObject.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;
using IraRationis.Graphics.Device.Models;

namespace IraRationis.Graphics.Descriptors.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct DescriptorHeapObject
{
    public GraphicsObjectHeader Header;

    public DescriptorHeapDescription Description;

    public ulong Start;

    public nint OwnedMemory;
}
