// /*
//  * @file SeparableFilterDraw.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\SeparableFilterDraw.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file SeparableFilterDraw.cs
 * @description Records the mip views, backing proof, and binding addresses for ordered filter execution.
 * @author Damon William
 * @date 2026-12-04
 */

using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.Drawing.Models;

internal sealed record SeparableFilterDraw(
    SeparableFilterPipeline Pipeline,
    PlanarColorTextureBinding Source,
    uint SourceMip,
    ColorPassAttachment Target,
    ulong Taps,
    TextureSource? RetainedTaps,
    ulong Parameters,
    TextureTransferBackingProof? Backing,
    D3D12_VIEWPORT Viewport,
    RECT Scissor);
