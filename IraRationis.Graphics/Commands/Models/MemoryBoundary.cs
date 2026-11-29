// SPDX-License-Identifier: GPL-3.0-or-later
// ABI and comparison conventions adapted from DexNom/VIctory victory-gpu/src/list.rs.

using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.Commands.Models;

internal readonly record struct MemoryBoundary(
    nint Host,
    MemoryWrite? Write,
    MemoryWait? Wait,
    DeferredCopy? Copy,
    VertexFetchDrawBoundary? Draw,
    RectangleDrawBoundary? Rectangle,
    TexturedDrawBoundary? Textured,
    ColorLutComputeBoundary? Compute,
    PlanarColorDrawBoundary? PlanarColor = null,
    IndexedUiBoundary? IndexedUi = null,
    PlanarColorTextureBinding? EntityMaskInput = null,
    MeshStencilPreparation? MeshPreparation = null,
    bool MeshComplete = false)
{
    internal bool IsScalarMemoryBoundary
    {
        get
        {
            return Write.HasValue || Wait.HasValue;
        }
    }

    internal bool IsDrawPreparation
    {
        get
        {
            if (Write.HasValue
                || Wait.HasValue
                || Copy.HasValue
                || Compute != null)
            {
                return false;
            }

            return Draw is { Complete: false } || Rectangle is { Complete: false }
                                               || Textured is { Complete: false } || PlanarColor is { Complete: false }
                                               || IndexedUi is { Complete: false } || EntityMaskInput != null
                                               || MeshPreparation != null;
        }
    }
}
