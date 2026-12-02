// SPDX-License-Identifier: GPL-3.0-or-later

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
