// /*
//  * @file MaximumDepthDraw.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\MaximumDepthDraw.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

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
