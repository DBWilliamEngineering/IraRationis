// /*
//  * @file BlockRegionCopyPolicy.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\BlockRegionCopyPolicy.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.Resources;

internal static class BlockRegionCopyPolicy
{
    internal static bool TryPlan(
        in ResourceDescription source,
        uint sourceSubresource,
        in ResourceDescription destination,
        uint destinationSubresource,
        uint x,
        uint y,
        in LinearCopyBox box,
        out BlockRegionCopyPlan plan)
    {
        plan = default(BlockRegionCopyPlan);

        // The shared pending-image ledger is allocation-wide. Do not admit partial
        // multi-mip/array destinations until that ledger becomes subresource-scoped.
        if (destinationSubresource != 0
            || destination.MipLevels != 1
            || destination.DepthOrArraySize != 1
            || (destination.Flags & 7U) != 0
            || (x & 3U) != 0
            || (y & 3U) != 0
            || !Texture2DGeometry.TryGetExtent(
                description: source,
                subresource: sourceSubresource,
                width: out var sourceWidth,
                height: out var sourceHeight)
            || !Texture2DGeometry.TryGetExtent(
                description: destination,
                subresource: 0,
                width: out var destinationWidth,
                height: out var destinationHeight)
            || (destinationWidth & 3U) != 0
            || (destinationHeight & 3U) != 0
            || box.Front != 0
            || box.Back != 1
            || box.Left >= box.Right
            || box.Top >= box.Bottom
            || box.Right > sourceWidth
            || box.Bottom > sourceHeight)
        {
            return false;
        }

        var sourceFormat = HostTextureViewFormats.BackingFormat(guest: source);
        var destinationFormat = HostTextureViewFormats.BackingFormat(guest: destination);

        var elementBytes = sourceFormat switch
        {
            3 or 4 => 16U,
            12 or 14 or 17 or 18 => 8U,
            var _ => 0U
        };

        var blockBytes = destinationFormat switch
        {
            71 or 72 or 80 or 81 => 8U,
            74 or 75 or 77 or 78 or 83 or 84 or 95 or 96 or 98 or 99 => 16U,
            var _ => 0U
        };

        var columns = box.Right - box.Left;
        var rows = box.Bottom - box.Top;

        // The geometry checks above bound dimensions to 16384, so these products
        // cannot overflow. Compare by subtraction before admitting destination offsets.
        if (elementBytes == 0
            || elementBytes != blockBytes
            || x > destinationWidth
            || y > destinationHeight
            || columns > (destinationWidth - x) / 4
            || rows > (destinationHeight - y) / 4
            || (ulong)columns * rows * elementBytes > 64UL << 20)
        {
            return false;
        }

        plan = new BlockRegionCopyPlan(
            SourceFormat: sourceFormat,
            DestinationFormat: destinationFormat,
            SourceSubresource: sourceSubresource,
            SourceX: box.Left,
            SourceY: box.Top,
            Columns: columns,
            Rows: rows,
            DestinationX: x,
            DestinationY: y,
            DestinationWidth: destinationWidth,
            DestinationHeight: destinationHeight,
            RowBytes: columns * elementBytes);

        return true;
    }
}
