/*
 * @file ShaderArchiveMatch.cs
 * @description Identifies a shader container and its native program in a local archive.
 * @author Damon William
 * @date 2026-11-28
 */

using IraRationis.Shaders.Native.Models;

namespace IraRationis.Game.Archives.Models;

public sealed record ShaderArchiveMatch(
    int ArchiveOffset,
    string? Name,
    NativeShaderStage Stage,
    int ProgramIndex,
    string ContainerSha256,
    string ProgramSha256,
    ReadOnlyMemory<byte> Container);
