// SPDX-License-Identifier: GPL-3.0-or-later

namespace IraRationis.Graphics.Textures.Models;

/// <summary>Full-subresource, bit-preserving transfer in storage-element coordinates.</summary>
internal readonly record struct BlockCopyPlan(
    uint SourceFormat,
    uint DestinationFormat,
    uint SourceWidth,
    uint SourceHeight,
    uint DestinationWidth,
    uint DestinationHeight,
    uint SourceSubresource,
    uint DestinationSubresource,
    uint Rows,
    uint RowBytes,
    bool RequiresBridge);
