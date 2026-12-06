// /*
//  * @file MeshGuestBuffer.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\MeshGuestBuffer.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 11-29-2026::12:11:23
//  */

/*
 * @file MeshGuestBuffer.cs
 * @description Describes a bounded byte range in a guest mesh buffer.
 * @author Damon William
 * @date 2026-11-29
 */

namespace IraRationis.Graphics.Drawing.Models;

internal readonly record struct MeshGuestBuffer(
    ulong Address,
    int Length);
