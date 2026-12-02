// SPDX-License-Identifier: GPL-3.0-or-later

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
