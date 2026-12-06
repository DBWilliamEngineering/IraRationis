// /*
//  * @file MeshStencilBindings.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\MeshStencilBindings.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 11-29-2026::12:11:23
//  */

/*
 * @file MeshStencilBindings.cs
 * @description Specifies the guest ranges consumed by the captured stencil mesh pipeline.
 * @author Damon William
 * @date 2026-11-29
 */

namespace IraRationis.Graphics.Drawing.Models;

internal readonly record struct MeshStencilBindings(
    MeshGuestBuffer Materials,
    MeshGuestBuffer Geometry,
    ulong ConstantsAddress);
