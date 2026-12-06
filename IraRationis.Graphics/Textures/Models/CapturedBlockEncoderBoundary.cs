// /*
//  * @file CapturedBlockEncoderBoundary.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\Models\CapturedBlockEncoderBoundary.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-02-2026::17:12:05
//  */

/*
 * @file CapturedBlockEncoderBoundary.cs
 * @description Retains the resource and dispatch contract for deferred block encoding.
 * @author Damon William
 * @date 2026-12-02
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

namespace IraRationis.Graphics.Textures.Models;

internal sealed record CapturedBlockEncoderBoundary(
    TextureSource Input,
    TextureSource Output,
    ulong ConstantHandle,
    uint InputMip,
    uint OutputMip,
    uint GroupsX,
    uint GroupsY,
    ulong InputAddress,
    ulong OutputAddress,
    TextureTransferBackingProof? BackingProof,
    bool EncodeBc7,
    string? NativeEncoderHash = null,
    uint InputFormat = 29,
    uint OutputFormat = 3);
