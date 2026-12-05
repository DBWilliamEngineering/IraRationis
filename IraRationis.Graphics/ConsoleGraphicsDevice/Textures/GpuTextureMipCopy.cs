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
            HostTextureViewFormats.BackingFormat(source) != HostTextureViewFormats.BackingFormat(destination))
        {
            return false;
        }

        return Math.Max(1UL, source.Width >> (int)sourceMip) ==
               Math.Max(1UL, destination.Width >> (int)destinationMip) &&
               Math.Max(1U, source.Height >> (int)sourceMip) ==
               Math.Max(1U, destination.Height >> (int)destinationMip);
    }

    private static bool IsColorMipCopySurface(in ResourceDescription description, uint mip)
    {
        const uint texture2D = (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_TEXTURE2D;
        const uint color = (uint)(D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET |
                                  D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS);
        const uint depthStencil = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL;
        const uint maximumMipCount = 15;

        return description.Dimension == texture2D && description.DepthOrArraySize == 1 &&
               description.MipLevels <= maximumMipCount && mip < description.MipLevels &&
               description.Width is > 0 and <= MaximumLinearCopyExtent &&
               description.Height is > 0 and <= MaximumLinearCopyExtent &&
               description.SampleCount == 1 && description.SampleQuality == 0 &&
               (description.Flags & color) != 0 && (description.Flags & depthStencil) == 0 &&
               TryLinearPixelBytes(description.Format, out _) && !IsColorLutCpuTextureShape(description);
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

        list->CopyTextureRegion(&destinationLocation, 0, 0, 0, &sourceLocation, null);
    }
}
