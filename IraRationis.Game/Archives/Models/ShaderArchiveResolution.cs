// /*
//  * @file ShaderArchiveResolution.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Game\Archives\Models\ShaderArchiveResolution.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 11-28-2026::21:11:58
//  */

/*
 * @file ShaderArchiveResolution.cs
 * @description Reports the result of resolving a captured shader program in an archive.
 * @author Damon William
 * @date 2026-11-28
 */

namespace IraRationis.Game.Archives.Models;

public enum ShaderArchiveResolution
{
    Missing,

    Ambiguous,

    StageMismatch,

    Resolved
}
