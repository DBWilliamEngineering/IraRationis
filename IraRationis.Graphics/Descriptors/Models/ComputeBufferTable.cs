// /*
//  * @file ComputeBufferTable.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Descriptors\Models\ComputeBufferTable.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Descriptors.Models;

internal readonly record struct ComputeBufferTable(
    BufferDescriptor Constant,
    BufferDescriptor Input,
    BufferDescriptor Output);
