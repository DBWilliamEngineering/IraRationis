// /*
//  * @file GpuColorReadback.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Commands\Models\GpuColorReadback.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.Commands.Models;

internal sealed record GpuColorReadback(
    nint Source,
    long SourceGeneration,
    nint Destination,
    long DestinationGeneration,
    ulong DestinationAddress,
    ulong DestinationOffset,
    uint Width,
    uint Height,
    uint Format,
    uint RowBytes,
    uint Pitch,
    ulong Bytes,
    TextureTransferBackingProof? Backing);
