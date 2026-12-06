// /*
//  * @file TextureBackingMatch.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Diagnostics\Models\TextureBackingMatch.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 11-29-2026::00:11:43
//  */

/*
 * @file TextureBackingMatch.cs
 * @description Describes what a historical and current physical backing snapshot have in common.
 * @author Damon William
 * @date 2026-11-29
 */

namespace IraRationis.Graphics.Diagnostics.Models;

internal enum TextureBackingMatch
{
    Unavailable,

    Different,

    Overlap,

    Exact
}
