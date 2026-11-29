/*
 * @file MultisampleResolveProbe.cs
 * @description Verifies a guest clear and resolve through the command queue with an authored color.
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
    private static void VerifyMultisampleResolve(nint queue, nint allocator)
    {
        const int rowPitch = D3D12.D3D12_TEXTURE_DATA_PITCH_ALIGNMENT;
        const uint renderTargetFlag = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        const uint colorFormat = (uint)DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;
        const uint readbackHeap = (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK;
        const uint renderTargetDescriptorKind = 20;
        const uint renderTargetHeapKind = (uint)D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
        const uint baseSubresource = 0;
        var destinationDescription = RasterTexture(1, 1, renderTargetFlag);
        var sourceDescription = destinationDescription;

        sourceDescription.SampleCount = 4;

        var wrongQuality = sourceDescription;

        wrongQuality.SampleQuality = 1;

        if (MultisampleColorPolicy.CanResolve(wrongQuality, baseSubresource, destinationDescription,
                baseSubresource, colorFormat) ||
            MultisampleColorPolicy.CanResolve(sourceDescription, baseSubresource, destinationDescription,
                baseSubresource + 1, colorFormat) ||
            !MultisampleColorPolicy.CanResolve(sourceDescription, baseSubresource, destinationDescription,
                baseSubresource, colorFormat))
        {
            throw new InvalidOperationException("Multisample resolve shape contract failed.");
        }

        if (!SupportsHostMultisampleColor(sourceDescription) ||
            !SupportsHostTextureAccess(colorFormat, D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_MULTISAMPLE_RESOLVE))
        {
            Console.WriteLine("[graphics-probe] RGBA8 4x color resolve unavailable on this adapter.");

            return;
        }

        nint source = 0;
        nint destination = 0;
        nint list = 0;
        nint readback = 0;

        try
        {
            source = CreateTransferProbeResource(sourceDescription);
            destination = CreateTransferProbeResource(destinationDescription);

            var listId = HostListId;
            var direct = (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT;

            CheckHostResult(NewList(0, direct, allocator, 0, &listId, &list), "multisample guest command list");
            RequireHostObject(list, "multisample guest command list");

            var descriptorBytes =
                stackalloc byte[(int)DescriptorStride(renderTargetHeapKind)];

            var descriptorHandle = (ulong)(nuint)descriptorBytes;
            var color = stackalloc float[] { 0, 1, 0, 1 };

            var clear = (delegate* unmanaged[Stdcall]<nint, ulong, float*, uint, RECT*, void>)
                Slot(list, GuestClearRenderTargetSlot);
            var resolve = (delegate* unmanaged[Stdcall]<nint, nint, uint, nint, uint, uint, void>)
                Slot(list, GuestResolveSubresourceSlot);

            RecordDescriptor(renderTargetDescriptorKind, renderTargetHeapKind, descriptorHandle, source, 0, null, 0);
            clear(list, descriptorHandle, color, 0, null);
            resolve(list, destination, baseSubresource, source, baseSubresource, colorFormat);

            if (GetResourceWriterQueue(source) != 0 || GetResourceWriterQueue(destination) != 0)
            {
                throw new InvalidOperationException("Multisample clear or resolve published before GPU submission.");
            }

            delegate* unmanaged[Stdcall]<nint, int> close = &CloseList;

            CheckHostResult(close(list), "close multisample guest command list");
            SubmitWithCommandMemory(queue, list, Host(list));

            var output = ((ResourceObject*)destination)->HostResource;

            RequireHostObject(output, "multisample resolve destination");
            CheckHostResult(CreateHostResource(HostBufferDescription(rowPitch), readbackHeap, CopyDestination,
                &readback), "multisample resolve readback");
            RequireHostObject(readback, "multisample resolve readback");

            using var consumer = AcquireUtilityContext(0, 0);

            TransitionHostResource(consumer.List, output, 0, CopySource);
            RecordHostTextureTransfer(consumer.List, output, readback, rowPitch,
                new HostTextureTransferFootprint(0, colorFormat, 1, 1, rowPitch, 0), false);
            TransitionHostResource(consumer.List, output, CopySource, 0);
            consumer.SubmitAndWait(queue);

            ReadOnlySpan<byte> expected = [0, 255, 0, 255];

            if (GetResourceWriterQueue(source) != queue || GetResourceWriterQueue(destination) != queue ||
                !ReadRasterPixels(readback, 1, 1, rowPitch).AsSpan().SequenceEqual(expected))
            {
                throw new InvalidOperationException("Multisample resolve readback or writer publication differs.");
            }

            Console.WriteLine("[graphics-probe] Guest RGBA8 4x clear and ordered resolve passed GPU readback.");
        }
        finally
        {
            ReleaseHostObject(readback);
            ReleaseProbe(ref list);
            ReleaseProbe(ref destination);
            ReleaseProbe(ref source);
        }
    }
}
