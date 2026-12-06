// SPDX-License-Identifier: GPL-3.0-or-later
// Independent ordered native color-region transfers. No inferred or fabricated resource contents.

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static bool TryPlanGpuColorRegion(in ResourceDescription source, uint sourceSubresource,
        in ResourceDescription destination, uint destinationSubresource, uint x, uint y, uint z,
        LinearCopyBox? box, out GpuTextureCopyRegion region)
    {
        region = default;

        if (z != 0 || !IsColorMipCopySurface(source, sourceSubresource) ||
            !IsColorMipCopySurface(destination, destinationSubresource) || source.Format != destination.Format ||
            HostTextureViewFormats.BackingFormat(source) != HostTextureViewFormats.BackingFormat(destination) ||
            !Texture2DGeometry.TryGetExtent(source, sourceSubresource, out var sw, out var sh) ||
            !Texture2DGeometry.TryGetExtent(destination, destinationSubresource, out var dw, out var dh))
        {
            return false;
        }

        var bounds = box ?? new LinearCopyBox { Right = sw, Bottom = sh, Back = 1 };

        if (bounds.Front != 0 || bounds.Back != 1 || bounds.Left >= bounds.Right ||
            bounds.Top >= bounds.Bottom || bounds.Right > sw || bounds.Bottom > sh || x >= dw || y >= dh)
        {
            return false;
        }

        var width = bounds.Right - bounds.Left;
        var height = bounds.Bottom - bounds.Top;
        if (width > dw - x || height > dh - y)
        {
            return false;
        }

        region = new GpuTextureCopyRegion(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom, x, y,
            x == 0 && y == 0 && width == dw && height == dh);

        return true;
    }

    private static bool TryRecordGpuColorRegionCopy(nint self, nint destination, uint x, uint y, uint z,
        nint source, nint box)
    {
        const uint subresourceLocation = (uint)D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        if (!TryReadLinearCopyLocation(destination, out var to) || to.Kind != subresourceLocation ||
            !TryReadLinearCopyLocation(source, out var from) || from.Kind != subresourceLocation ||
            to.Resource == from.Resource || !IsResource(to.Resource) || !IsResource(from.Resource))
        {
            return false;
        }

        LinearCopyBox? bounds = null;
        if (box != 0)
        {
            if (!TryReadLinearCopyBox(box, out var decoded))
            {
                return false;
            }

            bounds = decoded;
        }

        var sourceObject = (ResourceObject*)from.Resource;
        var destinationObject = (ResourceObject*)to.Resource;
        if (!TryPlanGpuColorRegion(sourceObject->Description, from.SubresourceIndex,
                destinationObject->Description, to.SubresourceIndex, x, y, z, bounds, out var region) ||
            !TryProveTextureTransferBacking(sourceObject, destinationObject, out var proof, out _, true) ||
            proof?.DestinationKind == ReservedTransferBacking)
        {
            return false;
        }

        // Existing generation retention, overlap checks and ordered execution remain the authority.
        return TryRecordGpuTextureTransfer(self, destinationObject, sourceObject,
            subresources: new GpuTextureSubresourceCopy(from.SubresourceIndex, to.SubresourceIndex, region),
            backingProof: proof);
    }
}
