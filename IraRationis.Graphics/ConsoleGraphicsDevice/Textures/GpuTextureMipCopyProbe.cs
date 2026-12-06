/*
 * @file GpuTextureMipCopyProbe.cs
 * @description Checks the guest's whole-mip copy and exact per-mip writer publication.
 * @author Damon William
 * @date 2026-11-29
 */

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyGpuTextureMipCopy(nint queue, nint allocator)
    {
        VerifyTextureTransferBackingContracts();
        VerifyGpuTextureMipCopyCase(queue, allocator, HostTextureViewFormats.Rgba8Unorm);
        VerifyGpuTextureMipCopyCase(queue, allocator, HostTextureViewFormats.Rgba8Srgb);
        VerifyGpuTextureMipCopyCase(queue, allocator, HostTextureViewFormats.Rgb11Float);
        VerifyGpuTextureMipCopyCase(queue, allocator, HostTextureViewFormats.Rgba8Unorm, true);
        VerifyTextureCopyAuthorityContracts();
        VerifyCpuOriginTextureCopy(queue, allocator);
        VerifyDepthStencilCopy(queue, allocator);
        VerifyGpuColorRegionCopy(queue, allocator);
    }

    private static void VerifyGpuTextureMipCopyCase(nint queue, nint allocator, uint storageFormat, bool array = false)
    {
        var sourceMip = array ? 5U : 2U;
        var destinationMip = array ? 3U : 1U;
        const uint colorTarget = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        const uint renderTargetHeapKind = (uint)D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
        const uint renderTargetDescriptorKind = 20;
        const int renderTargetDescriptorWords = 6;
        const uint readbackHeap = (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK;
        const int rowPitch = D3D12.D3D12_TEXTURE_DATA_PITCH_ALIGNMENT;
        var sourceDescription = RasterTexture(4, 4, colorTarget);
        var destinationDescription = RasterTexture(2, 2, colorTarget);

        sourceDescription.MipLevels = 3;
        sourceDescription.Format = storageFormat;
        destinationDescription.MipLevels = 2;
        destinationDescription.Format = storageFormat;
        if (array)
        {
            sourceDescription.DepthOrArraySize = 2;
            destinationDescription.DepthOrArraySize = 2;
        }

        if (storageFormat == HostTextureViewFormats.Rgba8Srgb)
        {
            const uint unorderedAccess = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
            sourceDescription.Flags |= unorderedAccess;
            destinationDescription.Flags |= unorderedAccess;
        }

        if (!CanCopyColorMips(sourceDescription, sourceMip, destinationDescription, destinationMip) ||
            CanCopyColorMips(sourceDescription, sourceMip - 1, destinationDescription, destinationMip) ||
            CanCopyColorMips(sourceDescription, sourceMip + 1, destinationDescription, destinationMip))
        {
            throw new InvalidOperationException("GPU mip copy dimensions or subresource bounds differ.");
        }

        nint source = 0;
        nint destination = 0;
        nint guestList = 0;
        nint readback = 0;

        try
        {
            source = CreateTransferProbeResource(sourceDescription);
            destination = CreateTransferProbeResource(destinationDescription);

            var listId = HostListId;
            var direct = (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT;

            CheckHostResult(NewList(0, direct, allocator, 0, &listId, &guestList), "GPU mip copy guest list");
            RequireHostObject(guestList, "GPU mip copy guest list");

            var token = stackalloc byte[(int)DescriptorStride(renderTargetHeapKind)];
            var handle = (ulong)(nuint)token;
            var view = array
                ? new RenderTargetClearView(D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2DARRAY, 2, 1, 1)
                : RenderTargetClearView.SingleTexture with { Mip = sourceMip };
            var copyFormat = storageFormat == HostTextureViewFormats.Rgba8Srgb
                ? HostTextureViewFormats.Rgba8Unorm
                : storageFormat;
            var descriptor = view.CreateHostView(copyFormat);
            var color = stackalloc float[] { 1, 0, 0, 1 };

            var clear = (delegate* unmanaged[Stdcall]<nint, ulong, float*, uint, RECT*, void>)
                Slot(guestList, GuestClearRenderTargetSlot);
            var copy = (delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, nint, nint, void>)
                Slot(guestList, GuestCopyTextureRegionSlot);
            var from = new LinearCopyLocation { Resource = source, SubresourceIndex = sourceMip };
            var to = new LinearCopyLocation { Resource = destination, SubresourceIndex = destinationMip };

            RecordDescriptor(renderTargetDescriptorKind, renderTargetHeapKind, handle, source, 0, (uint*)&descriptor,
                renderTargetDescriptorWords);

            clear(guestList, handle, color, 0, null);
            copy(guestList, (nint)(&to), 0, 0, 0, (nint)(&from), 0);

            if (GetColorSubresourceWriter(source, sourceMip) != 0 ||
                GetColorSubresourceWriter(destination, destinationMip) != 0)
            {
                throw new InvalidOperationException("GPU mip copy writer was published during recording.");
            }

            delegate* unmanaged[Stdcall]<nint, int> close = &CloseList;

            CheckHostResult(close(guestList), "close GPU mip copy guest list");
            SubmitWithCommandMemory(queue, guestList, Host(guestList));

            var output = ((ResourceObject*)destination)->HostResource;
            var footprint = new HostTextureTransferFootprint(destinationMip, copyFormat, 1, 1, rowPitch, 0);

            RequireHostObject(output, "GPU mip copy destination");
            CheckHostResult(CreateHostResource(HostBufferDescription(rowPitch), readbackHeap, CopyDestination,
                &readback), "GPU mip copy readback");
            RequireHostObject(readback, "GPU mip copy readback");

            using var consumer = AcquireUtilityContext(0, 0);

            TransitionHostResource(consumer.List, output, 0, CopySource, destinationMip);
            RecordHostTextureTransfer(consumer.List, output, readback, rowPitch, footprint, false);
            TransitionHostResource(consumer.List, output, CopySource, 0, destinationMip);
            consumer.SubmitAndWait(queue);

            ReadOnlySpan<byte> expected = storageFormat == HostTextureViewFormats.Rgb11Float
                ? [0xC0, 0x03, 0, 0]
                : [255, 0, 0, 255];

            if (!ReadRasterPixels(readback, 1, 1, rowPitch).AsSpan().SequenceEqual(expected) ||
                GetColorSubresourceWriter(source, sourceMip) != queue ||
                GetColorSubresourceWriter(destination, destinationMip) != queue ||
                GetColorSubresourceWriter(destination, 0) != 0 || GetResourceWriterQueue(destination) != 0 ||
                (array && (GetColorSubresourceWriter(source, 2) != 0 || GetColorSubresourceWriter(destination, 1) != 0)))
            {
                throw new InvalidOperationException("GPU mip copy readback or subresource writer differs.");
            }

            Console.WriteLine($"[graphics-probe] Guest GPU mip copy {(DXGI_FORMAT)storageFormat}: " +
                              $"readback and per-mip writer publication passed; array={array}.");
        }
        finally
        {
            ReleaseHostObject(readback);
            ReleaseProbe(ref guestList);
            ReleaseProbe(ref destination);
            ReleaseProbe(ref source);
        }
    }
}
