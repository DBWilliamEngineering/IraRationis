// /*
//  * @file ShaderArchiveMatch.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Game\Archives\Models\ShaderArchiveMatch.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 11-28-2026::21:11:57
//  */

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
