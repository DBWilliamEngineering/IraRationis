// /*
//  * @file BufferDescriptor.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Descriptors\Models\BufferDescriptor.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Descriptors.Models;

internal readonly record struct BufferDescriptor(
    DescriptorResourceIdentity Resource,
    BufferViewKind Kind,
    ulong Offset,
    ulong Length);
