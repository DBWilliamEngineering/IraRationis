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
