// SPDX-License-Identifier: GPL-3.0-or-later

namespace IraRationis.Graphics.Textures.Models;

internal sealed record CapturedBlockEncoderBoundary(
    TextureSource Input,
    TextureSource Output,
    ulong ConstantHandle,
    uint InputMip,
    uint OutputMip,
    uint GroupsX,
    uint GroupsY,
    ulong InputAddress,
    ulong OutputAddress,
    TextureTransferBackingProof? BackingProof);
