// SPDX-License-Identifier: GPL-3.0-or-later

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
