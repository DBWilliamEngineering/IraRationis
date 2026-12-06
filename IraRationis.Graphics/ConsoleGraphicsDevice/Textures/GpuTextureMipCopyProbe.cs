// /*
//  * @file GpuTextureMipCopyProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\GpuTextureMipCopyProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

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
    private static void VerifyGpuTextureMipCopy(
        nint queue,
        nint allocator)
    {
        VerifyTextureTransferBackingContracts();

        VerifyGpuTextureMipCopyCase(
            queue: queue,
            allocator: allocator,
            storageFormat: HostTextureViewFormats.Rgba8Unorm);

        VerifyGpuTextureMipCopyCase(
            queue: queue,
            allocator: allocator,
            storageFormat: HostTextureViewFormats.Rgba8Srgb);

        VerifyGpuTextureMipCopyCase(
            queue: queue,
            allocator: allocator,
            storageFormat: HostTextureViewFormats.Rgb11Float);

        VerifyGpuTextureMipCopyCase(
            queue: queue,
            allocator: allocator,
            storageFormat: HostTextureViewFormats.Rgba8Unorm,
            array: true);

        VerifyTextureCopyAuthorityContracts();

        VerifyCpuOriginTextureCopy(
            queue: queue,
            allocator: allocator);

        VerifyDepthStencilCopy(
            queue: queue,
            allocator: allocator);

        VerifyGpuColorRegionCopy(
            queue: queue,
            allocator: allocator);
    }

    private static void VerifyGpuTextureMipCopyCase(
        nint queue,
        nint allocator,
        uint storageFormat,
        bool array = false)
    {
        var sourceMip = array
            ? 5U
            : 2U;

        var destinationMip = array
            ? 3U
            : 1U;

        const uint colorTarget = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        const uint renderTargetHeapKind = (uint)D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
        const uint renderTargetDescriptorKind = 20;
        const int renderTargetDescriptorWords = 6;
        const uint readbackHeap = (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK;
        const int rowPitch = D3D12.D3D12_TEXTURE_DATA_PITCH_ALIGNMENT;

        var sourceDescription = RasterTexture(
            width: 4,
            height: 4,
            flags: colorTarget);

        var destinationDescription = RasterTexture(
            width: 2,
            height: 2,
            flags: colorTarget);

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

        if (!CanCopyColorMips(
                source: sourceDescription,
                sourceMip: sourceMip,
                destination: destinationDescription,
                destinationMip: destinationMip)
            || CanCopyColorMips(
                source: sourceDescription,
                sourceMip: sourceMip - 1,
                destination: destinationDescription,
                destinationMip: destinationMip)
            || CanCopyColorMips(
                source: sourceDescription,
                sourceMip: sourceMip + 1,
                destination: destinationDescription,
                destinationMip: destinationMip))
        {
            throw new InvalidOperationException(message: "GPU mip copy dimensions or subresource bounds differ.");
        }

        nint source = 0;
        nint destination = 0;
        nint guestList = 0;
        nint readback = 0;

        try
        {
            source = CreateTransferProbeResource(description: sourceDescription);
            destination = CreateTransferProbeResource(description: destinationDescription);

            var listId = HostListId;
            var direct = (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT;

            CheckHostResult(
                resultCode: NewList(
                    nodes: 0,
                    kind: direct,
                    allocator: allocator,
                    pipeline: 0,
                    iid: &listId,
                    output: &guestList),
                operation: "GPU mip copy guest list");

            RequireHostObject(
                value: guestList,
                name: "GPU mip copy guest list");

            var token = stackalloc byte[(int)DescriptorStride(kind: renderTargetHeapKind)];
            var handle = (ulong)(nuint)token;

            var view = array
                ? new RenderTargetClearView(
                    Dimension: D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2DARRAY,
                    Mip: 2,
                    FirstSlice: 1,
                    SliceCount: 1)
                : RenderTargetClearView.SingleTexture with { Mip = sourceMip };

            var copyFormat = storageFormat == HostTextureViewFormats.Rgba8Srgb
                ? HostTextureViewFormats.Rgba8Unorm
                : storageFormat;

            var descriptor = view.CreateHostView(format: copyFormat);
            var color = stackalloc float[] { 1, 0, 0, 1 };

            var clear = (delegate* unmanaged[Stdcall]<nint, ulong, float*, uint, RECT*, void>)
                Slot(
                    value: guestList,
                    index: GuestClearRenderTargetSlot);

            var copy = (delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, nint, nint, void>)
                Slot(
                    value: guestList,
                    index: GuestCopyTextureRegionSlot);

            var from = new LinearCopyLocation { Resource = source, SubresourceIndex = sourceMip };
            var to = new LinearCopyLocation { Resource = destination, SubresourceIndex = destinationMip };

            RecordDescriptor(
                kind: renderTargetDescriptorKind,
                heapKind: renderTargetHeapKind,
                handle: handle,
                resource: source,
                counter: 0,
                description: (uint*)&descriptor,
                words: renderTargetDescriptorWords);

            clear(
                guestList,
                handle,
                color,
                0,
                null);

            copy(
                guestList,
                (nint)(&to),
                0,
                0,
                0,
                (nint)(&from),
                0);

            if (GetColorSubresourceWriter(
                    value: source,
                    subresource: sourceMip)
                != 0
                || GetColorSubresourceWriter(
                    value: destination,
                    subresource: destinationMip)
                != 0)
            {
                throw new InvalidOperationException(message: "GPU mip copy writer was published during recording.");
            }

            delegate* unmanaged[Stdcall]<nint, int> close = &CloseList;

            CheckHostResult(
                resultCode: close(guestList),
                operation: "close GPU mip copy guest list");

            SubmitWithCommandMemory(
                queue: queue,
                list: guestList,
                hostList: Host(value: guestList));

            var output = ((ResourceObject*)destination)->HostResource;

            var footprint = new HostTextureTransferFootprint(
                Subresource: destinationMip,
                Format: copyFormat,
                Width: 1,
                Height: 1,
                RowPitch: rowPitch,
                Offset: 0);

            RequireHostObject(
                value: output,
                name: "GPU mip copy destination");

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: rowPitch),
                    heapKind: readbackHeap,
                    state: CopyDestination,
                    output: &readback),
                operation: "GPU mip copy readback");

            RequireHostObject(
                value: readback,
                name: "GPU mip copy readback");

            using var consumer = AcquireUtilityContext(
                uploadBytes: 0,
                descriptorCount: 0);

            TransitionHostResource(
                list: consumer.List,
                resource: output,
                before: 0,
                after: CopySource,
                subresource: destinationMip);

            RecordHostTextureTransfer(
                list: consumer.List,
                texture: output,
                buffer: readback,
                bufferBytes: rowPitch,
                footprint: footprint,
                upload: false);

            TransitionHostResource(
                list: consumer.List,
                resource: output,
                before: CopySource,
                after: 0,
                subresource: destinationMip);

            consumer.SubmitAndWait(queue: queue);

            ReadOnlySpan<byte> expected = storageFormat == HostTextureViewFormats.Rgb11Float
                ? [0xC0, 0x03, 0, 0]
                : [255, 0, 0, 255];

            if (!ReadRasterPixels(
                        readback: readback,
                        width: 1,
                        height: 1,
                        pitch: rowPitch)
                    .AsSpan()
                    .SequenceEqual(other: expected)
                || GetColorSubresourceWriter(
                    value: source,
                    subresource: sourceMip)
                != queue
                || GetColorSubresourceWriter(
                    value: destination,
                    subresource: destinationMip)
                != queue
                || GetColorSubresourceWriter(
                    value: destination,
                    subresource: 0)
                != 0
                || GetResourceWriterQueue(resource: destination) != 0
                || (array
                    && (GetColorSubresourceWriter(
                            value: source,
                            subresource: 2)
                        != 0
                        || GetColorSubresourceWriter(
                            value: destination,
                            subresource: 1)
                        != 0)))
            {
                throw new InvalidOperationException(message: "GPU mip copy readback or subresource writer differs.");
            }

            Console.WriteLine(
                value: $"[graphics-probe] Guest GPU mip copy {(DXGI_FORMAT)storageFormat}: "
                + $"readback and per-mip writer publication passed; array={array}.");
        }
        finally
        {
            ReleaseHostObject(value: readback);
            ReleaseProbe(value: ref guestList);
            ReleaseProbe(value: ref destination);
            ReleaseProbe(value: ref source);
        }
    }
}
