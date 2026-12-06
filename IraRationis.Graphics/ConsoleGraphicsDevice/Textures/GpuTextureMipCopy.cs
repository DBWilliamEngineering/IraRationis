/*
 * @file GpuTextureMipCopy.cs
 * @description Admits and records whole matching color mip copies from the ordinary guest slot.
 * @author Damon William
 * @date 2026-11-29
 */

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static bool TryRecordGpuMipCopy(nint self, nint destination, uint coordinateX, uint coordinateY,
        uint coordinateZ, nint source, nint box)
    {
        const uint subresourceLocation = (uint)D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;

        if (coordinateX != 0 || coordinateY != 0 || coordinateZ != 0 ||
            !TryReadLinearCopyLocation(destination, out var to) || to.Kind != subresourceLocation ||
            !TryReadLinearCopyLocation(source, out var from) || from.Kind != subresourceLocation ||
            to.Resource == from.Resource || !IsResource(to.Resource) || !IsResource(from.Resource))
        {
            return false;
        }

        var destinationObject = (ResourceObject*)to.Resource;
        var sourceObject = (ResourceObject*)from.Resource;

        if (!CanCopyColorMips(sourceObject->Description, from.SubresourceIndex, destinationObject->Description,
                to.SubresourceIndex) ||
            !Texture2DGeometry.TryGetExtent(sourceObject->Description, from.SubresourceIndex,
                out var width, out var height) ||
            (box != 0 && (!TryReadLinearCopyBox(box, out var region) || region.Left != 0 || region.Top != 0 ||
                          region.Front != 0 || region.Back != 1 || region.Right != width || region.Bottom != height)) ||
            !TryProveTextureTransferBacking(sourceObject, destinationObject, out var proof, out _,
                allowPrivateDestination: true) || proof?.DestinationKind == ReservedTransferBacking)
        {
            return false;
        }

        var subresources = new GpuTextureSubresourceCopy(from.SubresourceIndex, to.SubresourceIndex);

        return TryRecordGpuTextureTransfer(self, destinationObject, sourceObject, subresources: subresources,
            backingProof: proof);
    }

    private static bool HasOwnedTextureBacking(ResourceObject* resource)
    {
        // An IRX-owned heap or allocation gives the address-range check a stable backing identity.
        return IsHeap(resource->OwningHeap) ||
               (resource->OwnedMemory != 0 && resource->FreeHook == 0 &&
                resource->Address == (nuint)resource->OwnedMemory);
    }

    private static bool CanCopyColorMips(in ResourceDescription source, uint sourceMip,
        in ResourceDescription destination, uint destinationMip)
    {
        if (!IsColorMipCopySurface(source, sourceMip) || !IsColorMipCopySurface(destination, destinationMip) ||
            source.Format != destination.Format ||
            HostTextureViewFormats.BackingFormat(source) != HostTextureViewFormats.BackingFormat(destination) ||
            !Texture2DGeometry.TryGetExtent(source, sourceMip, out var sourceWidth, out var sourceHeight) ||
            !Texture2DGeometry.TryGetExtent(destination, destinationMip, out var destinationWidth, out var destinationHeight))
        {
            return false;
        }

        return sourceWidth == destinationWidth && sourceHeight == destinationHeight;
    }

    private static bool IsColorMipCopySurface(in ResourceDescription description, uint subresource)
    {
        const uint color = (uint)(D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET |
                                  D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS);

        // The subresource index includes the array slice. Do not shift the base
        // extent by that index: geometry computes the actual mip within its slice.
        return Texture2DGeometry.TryGetExtent(description, subresource, out _, out _) &&
               description.Width <= MaximumLinearCopyExtent && description.Height <= MaximumLinearCopyExtent &&
               (description.Flags & color) != 0 && TryLinearPixelBytes(description.Format, out _) &&
               !IsColorLutCpuTextureShape(description);
    }

    private static void RecordGpuTextureSubresourceCopy(ID3D12GraphicsCommandList* list, nint destination, nint source,
        in GpuTextureSubresourceCopy subresources)
    {
        const D3D12_TEXTURE_COPY_TYPE subresourceLocation =
            D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        var destinationLocation = new D3D12_TEXTURE_COPY_LOCATION
        {
            pResource = (ID3D12Resource*)destination,
            Type = subresourceLocation,
            SubresourceIndex = subresources.Destination
        };
        var sourceLocation = new D3D12_TEXTURE_COPY_LOCATION
        {
            pResource = (ID3D12Resource*)source,
            Type = subresourceLocation,
            SubresourceIndex = subresources.Source
        };

        if (subresources.Region is { } region)
        {
            var box = new LinearCopyBox
            {
                Left = region.Left, Top = region.Top, Front = 0,
                Right = region.Right, Bottom = region.Bottom, Back = 1
            };
            if (sizeof(LinearCopyBox) != sizeof(D3D12_BOX))
            {
                throw new InvalidOperationException("Native color copy box ABI mismatch.");
            }

            list->CopyTextureRegion(&destinationLocation, region.DestinationX, region.DestinationY, 0,
                &sourceLocation, (D3D12_BOX*)&box);
        }
        else
        {
            list->CopyTextureRegion(&destinationLocation, 0, 0, 0, &sourceLocation, null);
        }
    }
}
