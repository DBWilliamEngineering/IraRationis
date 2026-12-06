// /*
//  * @file CachedPipelineRange.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Shaders\Models\CachedPipelineRange.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 11-28-2026::17:11:34
//  */

/*
 * @file CachedPipelineRange.cs
 * @description Describes a bounded guest memory range referenced by a cached pipeline.
 * @author Damon William
 * @date 2026-11-28
 */

namespace IraRationis.Graphics.Shaders.Models;

internal readonly record struct CachedPipelineRange(
    ulong Address,
    int ByteCount);
