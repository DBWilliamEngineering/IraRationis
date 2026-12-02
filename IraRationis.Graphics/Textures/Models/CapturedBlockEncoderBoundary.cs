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
