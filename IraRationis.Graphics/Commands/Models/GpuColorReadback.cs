// SPDX-License-Identifier: GPL-3.0-or-later

using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.Commands.Models;

internal sealed record GpuColorReadback(nint Source, long SourceGeneration, nint Destination,
    long DestinationGeneration, ulong DestinationAddress, ulong DestinationOffset, uint Width, uint Height,
    uint Format, uint RowBytes, uint Pitch, ulong Bytes, TextureTransferBackingProof? Backing);
