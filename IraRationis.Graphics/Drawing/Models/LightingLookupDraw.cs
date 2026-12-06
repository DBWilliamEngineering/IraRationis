// /*
//  * @file LightingLookupDraw.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\LightingLookupDraw.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file LightingLookupDraw.cs
 * @description Retains a full-coverage lighting lookup draw until ordered submission.
 * @author Damon William
 * @date 2026-12-03
 */

using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.Drawing.Models;

internal readonly record struct LightingLookupDraw(
    ColorPassAttachment Target,
    ulong VertexDescriptor,
    D3D12_VIEWPORT Viewport,
    RECT Scissor,
    nint Root,
    nint Pipeline,
    string ProgramName,
    bool Diagnostic = false);
