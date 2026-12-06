// /*
//  * @file HostTextureTransferFootprint.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\Models\HostTextureTransferFootprint.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Textures.Models;

// Host-only placed footprints. The caller owns actual resource identities,
// native heap types, resource states, synchronization and subresource bounds.
// This helper never infers guest layout or authorizes a guest memory access.
internal readonly record struct HostTextureTransferFootprint(
    uint Subresource,
    uint Format,
    uint Width,
    uint Height,
    uint RowPitch,
    ulong Offset);
