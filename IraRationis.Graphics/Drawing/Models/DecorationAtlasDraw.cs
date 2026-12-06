// /*
//  * @file DecorationAtlasDraw.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\DecorationAtlasDraw.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Commands;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.Drawing.Models;

internal sealed record DecorationAtlasDraw(
    RecordedCommandState State,
    nint[] Heaps,
    ulong MaterialHandle,
    ulong ConstantsHandle,
    ColorPassAttachment[] Targets,
    D3D12_VIEWPORT Viewport,
    RECT Scissor,
    DecorationMaterialPass Pass,
    byte WritableOutputs);
