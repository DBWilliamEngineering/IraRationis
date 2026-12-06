// /*
//  * @file MemoryBoundary.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Commands\Models\MemoryBoundary.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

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

            return Draw is { Complete: false }
                || Rectangle is { Complete: false }
                || Textured is { Complete: false }
                || PlanarColor is { Complete: false }
                || IndexedUi is { Complete: false }
                || EntityMaskInput != null
                || MeshPreparation != null;
        }
    }
}
