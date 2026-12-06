// /*
//  * @file ComputeBufferView.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\Models\ComputeBufferView.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file ComputeBufferView.cs
 * @description Retains the byte interval and storage interpretation declared by a live guest descriptor.
 * @author Damon William
 * @date 2026-12-04
 */

using IraRationis.Shaders.Containers.Models;

namespace IraRationis.Graphics.Resources.Models;

internal readonly record struct ComputeBufferView(
    GuestBufferRange Range,
    PipelineResourceShape Shape,
    uint ElementBytes,
    bool Writable);
