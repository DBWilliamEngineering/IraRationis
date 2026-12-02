// SPDX-License-Identifier: GPL-3.0-or-later

namespace IraRationis.Graphics.Textures.Models;

internal sealed record DecorationDilationBoundary(
    TextureSource Stencil,
    TextureSource Color,
    ulong ConstantHandle,
    uint GroupsX,
    uint GroupsY,
    uint GroupsZ,
    uint Mip,
    TextureTransferBackingProof? BackingProof);
