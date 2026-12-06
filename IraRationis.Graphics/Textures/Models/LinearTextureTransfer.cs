// /*
//  * @file LinearTextureTransfer.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\Models\LinearTextureTransfer.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Textures.Models;

internal sealed record LinearTextureTransfer(
    LinearCopyLocation Source,
    LinearCopyLocation Destination,
    LinearSurface SourceSurface,
    LinearSurface DestinationSurface,
    LinearCopyBox Region,
    uint X,
    uint Y,
    LinearCopyPlan Plan,
    GuestLinearBackingProof? GuestBacking = null);
