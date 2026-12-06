// /*
//  * @file BlockCopyPolicy.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\BlockCopyPolicy.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.Resources;

internal static class BlockCopyPolicy
{
    internal static bool IsCompressed(
        uint format)
    {
        return format is >= 70 and <= 84 or >= 94 and <= 99;
    }

    private static uint BlockBytes(
        uint format)
    {
        return format switch
        {
            >= 70 and <= 72 or >= 79 and <= 81 => 8U,
            >= 73 and <= 78 or >= 82 and <= 84 or >= 94 and <= 99 => 16U,
            var _ => 0U
        };
    }

    private static uint Family(
        uint format)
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
            var _ => 0U
        };
    }

    private static uint PackedBytes(
        uint format)
    {
        // UINT/SINT storage formats only. Never reinterpret float color values.
        return format switch
        {
            3 or 4 => 16U,
            12 or 14 or 17 or 18 => 8U,
            var _ => 0U
        };
    }

    internal static bool TryPlan(
        in ResourceDescription source,
        uint sourceSubresource,
        in ResourceDescription destination,
        uint destinationSubresource,
        out BlockCopyPlan plan)
    {
        plan = default(BlockCopyPlan);

        if (!Texture2DGeometry.TryGetExtent(
                description: source,
                subresource: sourceSubresource,
                width: out var sourceWidth,
                height: out var sourceHeight)
            || !Texture2DGeometry.TryGetExtent(
                description: destination,
                subresource: destinationSubresource,
                width: out var destinationWidth,
                height: out var destinationHeight))
        {
            return false;
        }

        var sourceFormat = HostTextureViewFormats.BackingFormat(guest: source);
        var destinationFormat = HostTextureViewFormats.BackingFormat(guest: destination);
        var sourceBlockBytes = BlockBytes(format: sourceFormat);
        var destinationBlockBytes = BlockBytes(format: destinationFormat);
        var sourceCompressed = sourceBlockBytes != 0;
        var destinationCompressed = destinationBlockBytes != 0;

        // BC textures cannot be RTV/DSV/UAV resources. COPY_DEST is independent of these flags.
        if ((!sourceCompressed && !destinationCompressed)
            || (sourceCompressed && (source.Flags & 7U) != 0)
            || (destinationCompressed && (destination.Flags & 7U) != 0))
        {
            return false;
        }

        var sourceColumns = sourceCompressed
            ? (sourceWidth + 3U) / 4U
            : sourceWidth;

        var sourceRows = sourceCompressed
            ? (sourceHeight + 3U) / 4U
            : sourceHeight;

        var destinationColumns = destinationCompressed
            ? (destinationWidth + 3U) / 4U
            : destinationWidth;

        var destinationRows = destinationCompressed
            ? (destinationHeight + 3U) / 4U
            : destinationHeight;

        var sourceBytes = sourceCompressed
            ? sourceBlockBytes
            : PackedBytes(format: sourceFormat);

        var destinationBytes = destinationCompressed
            ? destinationBlockBytes
            : PackedBytes(format: destinationFormat);

        if (sourceBytes == 0
            || sourceBytes != destinationBytes
            || sourceColumns != destinationColumns
            || sourceRows != destinationRows)
        {
            return false;
        }

        if (sourceCompressed
            && destinationCompressed
            && (Family(format: sourceFormat) != Family(format: destinationFormat)
                || sourceWidth != destinationWidth
                || sourceHeight != destinationHeight))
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

        plan = new BlockCopyPlan(
            SourceFormat: sourceFormat,
            DestinationFormat: destinationFormat,
            SourceWidth: sourceWidth,
            SourceHeight: sourceHeight,
            DestinationWidth: destinationWidth,
            DestinationHeight: destinationHeight,
            SourceSubresource: sourceSubresource,
            DestinationSubresource: destinationSubresource,
            Rows: sourceRows,
            RowBytes: rowBytes,
            RequiresBridge: bridge);

        return true;
    }
}
