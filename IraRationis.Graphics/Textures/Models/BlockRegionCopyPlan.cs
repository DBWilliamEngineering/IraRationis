// SPDX-License-Identifier: GPL-3.0-or-later

namespace IraRationis.Graphics.Textures.Models;

/// <summary>A packed integer storage-element rectangle mapped to a block-compressed texel rectangle.</summary>
internal readonly record struct BlockRegionCopyPlan(
    uint SourceFormat, uint DestinationFormat, uint SourceSubresource,
    uint SourceX, uint SourceY, uint Columns, uint Rows,
    uint DestinationX, uint DestinationY, uint DestinationWidth, uint DestinationHeight, uint RowBytes)
{
    internal uint TexelWidth
    {
        get
        {
            return Columns * 4;
        }
    }

    internal uint TexelHeight
    {
        get
        {
            return Rows * 4;
        }
    }
}
