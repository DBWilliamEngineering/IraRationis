// /*
//  * @file NativeBufferInitializationBoundary.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Commands\Models\NativeBufferInitializationBoundary.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using IraRationis.Shaders.Compute;

namespace IraRationis.Graphics.Commands.Models;

internal readonly record struct NativeBufferInitializationTarget(
    ulong Handle,
    ulong DescriptorId,
    nint Resource,
    long Generation,
    ulong Address,
    int Bytes);

internal readonly record struct NativeBufferInitializationBoundary(
    NativeBufferInitializationPlan Plan,
    NativeBufferInitializationTarget Structured,
    NativeBufferInitializationTarget Scalar);
