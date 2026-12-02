// SPDX-License-Identifier: GPL-3.0-or-later
// Independent storage-element rules; desktop D3D12 copy/footprint contracts.

using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.Resources;

internal static class BlockCopyPolicy
{
    internal static bool IsCompressed(uint format)
    {
        return format is >= 70 and <= 84 or >= 94 and <= 99;
    }

    private static uint BlockBytes(uint format)
    {
        return format switch
        {
            >= 70 and <= 72 or >= 79 and <= 81 => 8U,
            >= 73 and <= 78 or >= 82 and <= 84 or >= 94 and <= 99 => 16U,
            _ => 0U
        };
    }

    private static uint Family(uint format)
    {
        return format switch
        {
            >= 70 and <= 72 => 70U,
            >= 73 and <= 75 => 73U,
            >= 76 and <= 78 => 76U,
            >= 79 and <= 81 => 79U,
            >= 82 and <= 84 => 82U,
            >= 94 and <= 96 => 94U,
            >= 97 and <= 99 => 97U,
            _ => 0U
        };
    }

    private static uint PackedBytes(uint format)
    {
        // UINT/SINT storage formats only. Never reinterpret float color values.
        return format switch
        {
            3 or 4 => 16U,
            12 or 14 or 17 or 18 => 8U,
            _ => 0U
        };
    }

    internal static bool TryPlan(in ResourceDescription source, uint sourceSubresource,
        in ResourceDescription destination, uint destinationSubresource, out BlockCopyPlan plan)
    {
        plan = default;

        if (!Texture2DGeometry.TryGetExtent(source, sourceSubresource, out var sourceWidth, out var sourceHeight) ||
            !Texture2DGeometry.TryGetExtent(destination, destinationSubresource, out var destinationWidth,
                out var destinationHeight))
        {
            return false;
        }

        var sourceFormat = HostTextureViewFormats.BackingFormat(source);
        var destinationFormat = HostTextureViewFormats.BackingFormat(destination);
        var sourceBlockBytes = BlockBytes(sourceFormat);
        var destinationBlockBytes = BlockBytes(destinationFormat);
        var sourceCompressed = sourceBlockBytes != 0;
        var destinationCompressed = destinationBlockBytes != 0;

        // BC textures cannot be RTV/DSV/UAV resources. COPY_DEST is independent of these flags.
        if ((!sourceCompressed && !destinationCompressed) ||
            (sourceCompressed && (source.Flags & 7U) != 0) ||
            (destinationCompressed && (destination.Flags & 7U) != 0))
        {
            return false;
        }

        var sourceColumns = sourceCompressed ? (sourceWidth + 3U) / 4U : sourceWidth;
        var sourceRows = sourceCompressed ? (sourceHeight + 3U) / 4U : sourceHeight;
        var destinationColumns = destinationCompressed ? (destinationWidth + 3U) / 4U : destinationWidth;
        var destinationRows = destinationCompressed ? (destinationHeight + 3U) / 4U : destinationHeight;
        var sourceBytes = sourceCompressed ? sourceBlockBytes : PackedBytes(sourceFormat);
        var destinationBytes = destinationCompressed ? destinationBlockBytes : PackedBytes(destinationFormat);

        if (sourceBytes == 0 || sourceBytes != destinationBytes || sourceColumns != destinationColumns ||
            sourceRows != destinationRows)
        {
            return false;
        }

        if (sourceCompressed && destinationCompressed &&
            (Family(sourceFormat) != Family(destinationFormat) || sourceWidth != destinationWidth ||
             sourceHeight != destinationHeight))
        {
            return false;
        }

        // For cross-format copies use two valid same-format native footprints on one GPU buffer.
        // This also handles edge mips (1-3 texels) and does not depend on vendor reinterpret-copy quirks.
        var bridge = sourceCompressed != destinationCompressed;
        var rowBytes = checked(sourceColumns * sourceBytes);

        if ((ulong)rowBytes * sourceRows > 64UL << 20)
        {
            return false;
        }

        plan = new BlockCopyPlan(sourceFormat, destinationFormat, sourceWidth, sourceHeight,
            destinationWidth, destinationHeight, sourceSubresource, destinationSubresource,
            sourceRows, rowBytes, bridge);

        return true;
    }
}
