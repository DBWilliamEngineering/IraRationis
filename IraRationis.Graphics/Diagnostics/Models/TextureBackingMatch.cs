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
