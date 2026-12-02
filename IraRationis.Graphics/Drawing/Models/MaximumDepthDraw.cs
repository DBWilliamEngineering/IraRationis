// SPDX-License-Identifier: GPL-3.0-or-later

using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.Drawing.Models;

internal sealed record MaximumDepthDraw(
    PlanarColorTextureBinding Source,
    nint Target,
    long Generation,
    nint TargetHost,
    nuint Dsv,
    nint Root,
    nint Pipeline,
    ulong VertexAddress,
    uint VertexCount,
    int VertexBytes,
    D3D12_VIEWPORT Viewport,
    RECT Scissor,
    TextureTransferBackingProof? BackingProof);
