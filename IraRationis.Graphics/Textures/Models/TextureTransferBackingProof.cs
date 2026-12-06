// /*
//  * @file TextureTransferBackingProof.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\Models\TextureTransferBackingProof.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Collections.Immutable;
using MappedBackingRun = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.Textures.Models;

internal sealed record TextureTransferBackingProof(
    ulong SourceAddress,
    ulong SourceBytes,
    ulong DestinationAddress,
    ulong DestinationBytes,
    ImmutableArray<MappedBackingRun> SourceRuns,
    ImmutableArray<MappedBackingRun> DestinationRuns,
    string DestinationKind = "complete");
