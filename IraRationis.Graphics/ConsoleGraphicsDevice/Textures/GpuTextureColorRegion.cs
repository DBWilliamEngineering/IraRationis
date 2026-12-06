// /*
//  * @file GpuTextureColorRegion.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\GpuTextureColorRegion.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static bool TryPlanGpuColorRegion(
        in ResourceDescription source,
        uint sourceSubresource,
        in ResourceDescription destination,
        uint destinationSubresource,
        uint x,
        uint y,
        uint z,
        LinearCopyBox? box,
        out GpuTextureCopyRegion region)
    {
        region = default(GpuTextureCopyRegion);

        if (z != 0
            || !IsColorMipCopySurface(
                description: source,
                subresource: sourceSubresource)
            || !IsColorMipCopySurface(
                description: destination,
                subresource: destinationSubresource)
            || source.Format != destination.Format
            || HostTextureViewFormats.BackingFormat(guest: source)
            != HostTextureViewFormats.BackingFormat(guest: destination)
            || !Texture2DGeometry.TryGetExtent(
                description: source,
                subresource: sourceSubresource,
                width: out var sw,
                height: out var sh)
            || !Texture2DGeometry.TryGetExtent(
                description: destination,
                subresource: destinationSubresource,
                width: out var dw,
                height: out var dh))
        {
            return false;
        }

        var bounds = box ?? new LinearCopyBox { Right = sw, Bottom = sh, Back = 1 };

        if (bounds.Front != 0
            || bounds.Back != 1
            || bounds.Left >= bounds.Right
            || bounds.Top >= bounds.Bottom
            || bounds.Right > sw
            || bounds.Bottom > sh
            || x >= dw
            || y >= dh)
        {
            return false;
        }

        var width = bounds.Right - bounds.Left;
        var height = bounds.Bottom - bounds.Top;

        if (width > dw - x || height > dh - y)
        {
            return false;
        }

        region = new GpuTextureCopyRegion(
            Left: bounds.Left,
            Top: bounds.Top,
            Right: bounds.Right,
            Bottom: bounds.Bottom,
            DestinationX: x,
            DestinationY: y,
            CoversDestination: x == 0 && y == 0 && width == dw && height == dh);

        return true;
    }

    private static bool TryRecordGpuColorRegionCopy(
        nint self,
        nint destination,
        uint x,
        uint y,
        uint z,
        nint source,
        nint box)
    {
        const uint subresourceLocation = (uint)D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;

        if (!TryReadLinearCopyLocation(
                address: destination,
                location: out var to)
            || to.Kind != subresourceLocation
            || !TryReadLinearCopyLocation(
                address: source,
                location: out var from)
            || from.Kind != subresourceLocation
            || to.Resource == from.Resource
            || !IsResource(value: to.Resource)
            || !IsResource(value: from.Resource))
        {
            return false;
        }

        LinearCopyBox? bounds = null;

        if (box != 0)
        {
            if (!TryReadLinearCopyBox(
                    address: box,
                    box: out var decoded))
            {
                return false;
            }

            bounds = decoded;
        }

        var sourceObject = (ResourceObject*)from.Resource;
        var destinationObject = (ResourceObject*)to.Resource;

        if (!TryPlanGpuColorRegion(
                source: sourceObject->Description,
                sourceSubresource: from.SubresourceIndex,
                destination: destinationObject->Description,
                destinationSubresource: to.SubresourceIndex,
                x: x,
                y: y,
                z: z,
                box: bounds,
                region: out var region)
            || !TryProveTextureTransferBacking(
                source: sourceObject,
                destination: destinationObject,
                proof: out var proof,
                reason: out var _,
                allowPrivateDestination: true)
            || proof?.DestinationKind == ReservedTransferBacking)
        {
            return false;
        }

        // Existing generation retention, overlap checks and ordered execution remain the authority.
        return TryRecordGpuTextureTransfer(
            self: self,
            destination: destinationObject,
            source: sourceObject,
            subresources: new GpuTextureSubresourceCopy(
                Source: from.SubresourceIndex,
                Destination: to.SubresourceIndex,
                Region: region),
            backingProof: proof);
    }
}
