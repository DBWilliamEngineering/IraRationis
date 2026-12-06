// /*
//  * @file DescriptorMetadata.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Descriptors\Models\DescriptorMetadata.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Descriptors.Models;

internal sealed record DescriptorMetadata(
    uint Kind,
    nint Resource,
    long ResourceGeneration,
    nint Counter,
    long CounterGeneration,
    byte[]? Description,
    byte[]? Extra);
