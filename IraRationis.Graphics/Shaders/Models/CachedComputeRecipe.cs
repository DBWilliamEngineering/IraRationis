// /*
//  * @file CachedComputeRecipe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Shaders\Models\CachedComputeRecipe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 11-28-2026::23:11:24
//  */

/*
 * @file CachedComputeRecipe.cs
 * @description Identifies an archive shader and the exact cached descriptor payloads it can replace.
 * @author Damon William
 * @date 2026-11-28
 */

namespace IraRationis.Graphics.Shaders.Models;

internal sealed record CachedComputeRecipe(
    string Name,
    int ArchiveMarkerOffset,
    string ContainerHash,
    int CodeBytes,
    string CodeHash,
    string StateHash,
    string OutputHash,
    int BindingBytes,
    string BindingHash);
