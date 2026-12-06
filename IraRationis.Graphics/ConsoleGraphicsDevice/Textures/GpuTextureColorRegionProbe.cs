// /*
//  * @file GpuTextureColorRegionProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\GpuTextureColorRegionProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyGpuColorRegionCopy(
        nint queue,
        nint allocator)
    {
        var from = RasterTexture(
            width: 4,
            height: 4,
            flags: 1);

        var to = RasterTexture(
            width: 2,
            height: 2,
            flags: 1);

        var box = new LinearCopyBox { Left = 1, Top = 1, Right = 3, Bottom = 3, Back = 1 };

        if (!TryPlanGpuColorRegion(
                source: from,
                sourceSubresource: 0,
                destination: to,
                destinationSubresource: 0,
                x: 0,
                y: 0,
                z: 0,
                box: box,
                region: out var full)
            || !full.CoversDestination
            || !TryPlanGpuColorRegion(
                source: from,
                sourceSubresource: 0,
                destination: from,
                destinationSubresource: 0,
                x: 1,
                y: 1,
                z: 0,
                box: box,
                region: out var partial)
            || partial.CoversDestination
            || TryPlanGpuColorRegion(
                source: from,
                sourceSubresource: 0,
                destination: to,
                destinationSubresource: 0,
                x: 1,
                y: 0,
                z: 0,
                box: box,
                region: out var _)
            || TryPlanGpuColorRegion(
                source: from,
                sourceSubresource: 0,
                destination: to,
                destinationSubresource: 0,
                x: 0,
                y: 0,
                z: 1,
                box: box,
                region: out var _)
            || TryPlanGpuColorRegion(
                source: from,
                sourceSubresource: 0,
                destination: to,
                destinationSubresource: 0,
                x: 0,
                y: 0,
                z: 0,
                box: null,
                region: out var _)
            || TryPlanGpuColorRegion(
                source: from,
                sourceSubresource: 1,
                destination: to,
                destinationSubresource: 0,
                x: 0,
                y: 0,
                z: 0,
                box: box,
                region: out var _))
        {
            throw new InvalidOperationException(message: "GPU region-copy geometry contract failed.");
        }

        VerifyGpuColorRegionCase(
            queue: queue,
            allocator: allocator,
            fullDestination: true);

        VerifyGpuColorRegionCase(
            queue: queue,
            allocator: allocator,
            fullDestination: false);
    }

    private static void VerifyGpuColorRegionCase(
        nint queue,
        nint allocator,
        bool fullDestination)
    {
        const uint format = HostTextureViewFormats.Rgba8Unorm;
        const uint renderTargetHeapKind = (uint)D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
        const uint renderTargetDescriptorKind = 20;
        const int renderTargetDescriptorWords = 6;
        const int rowPitch = 256;

        var extent = fullDestination
            ? 2U
            : 4U;

        var origin = fullDestination
            ? 0U
            : 1U;

        var sourceDescription = RasterTexture(
            width: 4,
            height: 4,
            flags: 1);

        var destinationDescription = RasterTexture(
            width: (int)extent,
            height: (int)extent,
            flags: 1);

        sourceDescription.Format = format;
        destinationDescription.Format = format;
        nint source = 0, destination = 0, guestList = 0, readback = 0;

        try
        {
            source = CreateTransferProbeResource(description: sourceDescription);
            destination = CreateTransferProbeResource(description: destinationDescription);
            var listId = HostListId;

            CheckHostResult(
                resultCode: NewList(
                    nodes: 0,
                    kind: 0,
                    allocator: allocator,
                    pipeline: 0,
                    iid: &listId,
                    output: &guestList),
                operation: "region copy guest list");

            RequireHostObject(
                value: guestList,
                name: "region copy guest list");

            var stride = (int)DescriptorStride(kind: renderTargetHeapKind);
            var tokens = stackalloc byte[stride * 2];
            var sourceHandle = (ulong)(nuint)tokens;
            var destinationHandle = sourceHandle + (uint)stride;
            var descriptor = RenderTargetClearView.SingleTexture.CreateHostView(format: format);

            var clear = (delegate* unmanaged[Stdcall]<nint, ulong, float*, uint, RECT*, void>)
                Slot(
                    value: guestList,
                    index: GuestClearRenderTargetSlot);

            var copy = (delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, nint, nint, void>)
                Slot(
                    value: guestList,
                    index: GuestCopyTextureRegionSlot);

            var red = stackalloc float[] { 1, 0, 0, 1 };
            var green = stackalloc float[] { 0, 1, 0, 1 };
            var blue = stackalloc float[] { 0, 0, 1, 1 };

            RecordDescriptor(
                kind: renderTargetDescriptorKind,
                heapKind: renderTargetHeapKind,
                handle: sourceHandle,
                resource: source,
                counter: 0,
                description: (uint*)&descriptor,
                words: renderTargetDescriptorWords);

            clear(
                guestList,
                sourceHandle,
                red,
                0,
                null);

            var inner = new RECT { left = 1, top = 1, right = 3, bottom = 3 };

            clear(
                guestList,
                sourceHandle,
                green,
                1,
                &inner);

            if (!fullDestination)
            {
                RecordDescriptor(
                    kind: renderTargetDescriptorKind,
                    heapKind: renderTargetHeapKind,
                    handle: destinationHandle,
                    resource: destination,
                    counter: 0,
                    description: (uint*)&descriptor,
                    words: renderTargetDescriptorWords);

                clear(
                    guestList,
                    destinationHandle,
                    blue,
                    0,
                    null);
            }

            var from = new LinearCopyLocation { Resource = source, SubresourceIndex = 0 };
            var to = new LinearCopyLocation { Resource = destination, SubresourceIndex = 0 };
            var box = new LinearCopyBox { Left = 1, Top = 1, Right = 3, Bottom = 3, Back = 1 };

            copy(
                guestList,
                (nint)(&to),
                origin,
                origin,
                0,
                (nint)(&from),
                (nint)(&box));

            if (GetColorSubresourceWriter(
                    value: destination,
                    subresource: 0)
                != 0)
            {
                throw new InvalidOperationException(message: "Region copy published before GPU execution.");
            }

            delegate* unmanaged[Stdcall]<nint, int> close = &CloseList;

            CheckHostResult(
                resultCode: close(guestList),
                operation: "close region copy guest list");

            _ = SubmitWithCommandMemory(
                queue: queue,
                list: guestList,
                hostList: Host(value: guestList));

            var output = ((ResourceObject*)destination)->HostResource;

            RequireHostObject(
                value: output,
                name: "region copy destination");

            var bytes = (ulong)rowPitch * extent;

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: bytes),
                    heapKind: 3,
                    state: CopyDestination,
                    output: &readback),
                operation: "region copy readback");

            RequireHostObject(
                value: readback,
                name: "region copy readback");

            using var consumer = AcquireUtilityContext(
                uploadBytes: 0,
                descriptorCount: 0);

            TransitionHostResource(
                list: consumer.List,
                resource: output,
                before: 0,
                after: CopySource,
                subresource: 0);

            RecordHostTextureTransfer(
                list: consumer.List,
                texture: output,
                buffer: readback,
                bufferBytes: bytes,
                footprint: new HostTextureTransferFootprint(
                    Subresource: 0,
                    Format: format,
                    Width: extent,
                    Height: extent,
                    RowPitch: rowPitch,
                    Offset: 0),
                upload: false);

            TransitionHostResource(
                list: consumer.List,
                resource: output,
                before: CopySource,
                after: 0,
                subresource: 0);

            consumer.SubmitAndWait(queue: queue);

            var pixels = ReadRasterPixels(
                readback: readback,
                width: (int)extent,
                height: (int)extent,
                pitch: rowPitch);

            for (var y = 0U; y < extent; y++)
            {
                for (var x = 0U; x < extent; x++)
                {
                    var copiedPixel = x >= origin && y >= origin && x < origin + 2 && y < origin + 2;

                    ReadOnlySpan<byte> expected = copiedPixel
                        ? [0, 255, 0, 255]
                        : [0, 0, 255, 255];

                    if (!pixels
                            .AsSpan(
                                start: (int)((y * extent + x) * 4),
                                length: 4)
                            .SequenceEqual(other: expected))
                    {
                        throw new InvalidOperationException(
                            message: "GPU region copy changed or omitted expected texels.");
                    }
                }
            }

            if (GetColorSubresourceWriter(
                    value: destination,
                    subresource: 0)
                != queue)
            {
                throw new InvalidOperationException(
                    message: "GPU region copy did not publish the completed destination.");
            }

            Console.WriteLine(
                value: $"[graphics-probe] GPU color region readback passed; fullDestination={fullDestination}.");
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
