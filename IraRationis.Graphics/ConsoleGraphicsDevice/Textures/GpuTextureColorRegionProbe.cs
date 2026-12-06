// SPDX-License-Identifier: GPL-3.0-or-later
// Authored native GPU copies with independent readback; no title-specific fixtures.

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyGpuColorRegionCopy(nint queue, nint allocator)
    {
        var from = RasterTexture(4, 4, 1);
        var to = RasterTexture(2, 2, 1);
        var box = new LinearCopyBox { Left = 1, Top = 1, Right = 3, Bottom = 3, Back = 1 };
        if (!TryPlanGpuColorRegion(from, 0, to, 0, 0, 0, 0, box, out var full) || !full.CoversDestination ||
            !TryPlanGpuColorRegion(from, 0, from, 0, 1, 1, 0, box, out var partial) || partial.CoversDestination ||
            TryPlanGpuColorRegion(from, 0, to, 0, 1, 0, 0, box, out _) ||
            TryPlanGpuColorRegion(from, 0, to, 0, 0, 0, 1, box, out _) ||
            TryPlanGpuColorRegion(from, 0, to, 0, 0, 0, 0, null, out _) ||
            TryPlanGpuColorRegion(from, 1, to, 0, 0, 0, 0, box, out _))
        {
            throw new InvalidOperationException("GPU region-copy geometry contract failed.");
        }

        VerifyGpuColorRegionCase(queue, allocator, true);
        VerifyGpuColorRegionCase(queue, allocator, false);
    }

    private static void VerifyGpuColorRegionCase(nint queue, nint allocator, bool fullDestination)
    {
        const uint format = HostTextureViewFormats.Rgba8Unorm;
        const uint renderTargetHeapKind = (uint)D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
        const uint renderTargetDescriptorKind = 20;
        const int renderTargetDescriptorWords = 6;
        const int rowPitch = 256;
        var extent = fullDestination ? 2U : 4U;
        var origin = fullDestination ? 0U : 1U;
        var sourceDescription = RasterTexture(4, 4, 1);
        var destinationDescription = RasterTexture((int)extent, (int)extent, 1);
        sourceDescription.Format = format;
        destinationDescription.Format = format;
        nint source = 0, destination = 0, guestList = 0, readback = 0;
        try
        {
            source = CreateTransferProbeResource(sourceDescription);
            destination = CreateTransferProbeResource(destinationDescription);
            var listId = HostListId;
            CheckHostResult(NewList(0, 0, allocator, 0, &listId, &guestList), "region copy guest list");
            RequireHostObject(guestList, "region copy guest list");
            var stride = (int)DescriptorStride(renderTargetHeapKind);
            var tokens = stackalloc byte[stride * 2];
            var sourceHandle = (ulong)(nuint)tokens;
            var destinationHandle = sourceHandle + (uint)stride;
            var descriptor = RenderTargetClearView.SingleTexture.CreateHostView(format);
            var clear = (delegate* unmanaged[Stdcall]<nint, ulong, float*, uint, RECT*, void>)
                Slot(guestList, GuestClearRenderTargetSlot);
            var copy = (delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, nint, nint, void>)
                Slot(guestList, GuestCopyTextureRegionSlot);
            var red = stackalloc float[] { 1, 0, 0, 1 };
            var green = stackalloc float[] { 0, 1, 0, 1 };
            var blue = stackalloc float[] { 0, 0, 1, 1 };
            RecordDescriptor(renderTargetDescriptorKind, renderTargetHeapKind, sourceHandle, source, 0,
                (uint*)&descriptor, renderTargetDescriptorWords);
            clear(guestList, sourceHandle, red, 0, null);
            var inner = new RECT { left = 1, top = 1, right = 3, bottom = 3 };
            clear(guestList, sourceHandle, green, 1, &inner);
            if (!fullDestination)
            {
                RecordDescriptor(renderTargetDescriptorKind, renderTargetHeapKind, destinationHandle, destination, 0,
                    (uint*)&descriptor, renderTargetDescriptorWords);
                clear(guestList, destinationHandle, blue, 0, null);
            }

            var from = new LinearCopyLocation { Resource = source, SubresourceIndex = 0 };
            var to = new LinearCopyLocation { Resource = destination, SubresourceIndex = 0 };
            var box = new LinearCopyBox { Left = 1, Top = 1, Right = 3, Bottom = 3, Back = 1 };
            copy(guestList, (nint)(&to), origin, origin, 0, (nint)(&from), (nint)(&box));
            if (GetColorSubresourceWriter(destination, 0) != 0)
            {
                throw new InvalidOperationException("Region copy published before GPU execution.");
            }

            delegate* unmanaged[Stdcall]<nint, int> close = &CloseList;
            CheckHostResult(close(guestList), "close region copy guest list");
            _ = SubmitWithCommandMemory(queue, guestList, Host(guestList));
            var output = ((ResourceObject*)destination)->HostResource;
            RequireHostObject(output, "region copy destination");
            var bytes = (ulong)rowPitch * extent;
            CheckHostResult(CreateHostResource(HostBufferDescription(bytes), 3, CopyDestination, &readback),
                "region copy readback");
            RequireHostObject(readback, "region copy readback");
            using var consumer = AcquireUtilityContext(0, 0);
            TransitionHostResource(consumer.List, output, 0, CopySource, 0);
            RecordHostTextureTransfer(consumer.List, output, readback, bytes,
                new HostTextureTransferFootprint(0, format, extent, extent, rowPitch, 0), false);
            TransitionHostResource(consumer.List, output, CopySource, 0, 0);
            consumer.SubmitAndWait(queue);
            var pixels = ReadRasterPixels(readback, (int)extent, (int)extent, rowPitch);
            for (var y = 0U; y < extent; y++)
            {
                for (var x = 0U; x < extent; x++)
                {
                    var copiedPixel = x >= origin && y >= origin && x < origin + 2 && y < origin + 2;
                    ReadOnlySpan<byte> expected = copiedPixel ? [0, 255, 0, 255] : [0, 0, 255, 255];
                    if (!pixels.AsSpan((int)((y * extent + x) * 4), 4).SequenceEqual(expected))
                    {
                        throw new InvalidOperationException("GPU region copy changed or omitted expected texels.");
                    }
                }
            }

            if (GetColorSubresourceWriter(destination, 0) != queue)
            {
                throw new InvalidOperationException("GPU region copy did not publish the completed destination.");
            }

            Console.WriteLine($"[graphics-probe] GPU color region readback passed; fullDestination={fullDestination}.");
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
