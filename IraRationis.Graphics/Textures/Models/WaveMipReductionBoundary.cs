// /*
//  * @file WaveMipReductionBoundary.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\Models\WaveMipReductionBoundary.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Collections.Immutable;
using MappedBackingRun = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.Textures.Models;

internal sealed record WaveMipReductionBoundary(
    TextureSource Input,
    TextureSource[] Outputs,
    ulong ConstantHandle,
    uint SourceMip,
    uint GroupsX,
    uint GroupsY,
    ulong Address,
    ulong Bytes,
    ImmutableArray<MappedBackingRun> Backing);
