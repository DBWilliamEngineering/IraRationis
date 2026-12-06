// /*
//  * @file RegionSampleBoundary.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\Models\RegionSampleBoundary.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-03-2026::15:12:39
//  */

/*
 * @file RegionSampleBoundary.cs
 * @description Retains sampled-image bindings until ordered submission.
 * @author Damon William
 * @date 2026-12-03
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using IraRationis.Shaders.Compute;

namespace IraRationis.Graphics.Textures.Models;

internal sealed record RegionSampleBoundary(
    TextureSource Input,
    TextureSource Output,
    ulong ConstantHandle,
    uint GroupsX,
    uint GroupsY,
    ulong InputAddress,
    ulong OutputAddress,
    TextureTransferBackingProof? Backing,
    RegionSampleCompiler.Operation Operation);
