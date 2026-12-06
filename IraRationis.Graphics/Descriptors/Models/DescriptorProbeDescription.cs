// /*
//  * @file DescriptorProbeDescription.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Descriptors\Models\DescriptorProbeDescription.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Descriptors.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct DescriptorProbeDescription
{
    public DescriptorHeapDescription Description;

    public DescriptorPlacement Placement;
}
