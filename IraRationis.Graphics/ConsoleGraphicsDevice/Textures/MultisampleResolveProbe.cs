// /*
//  * @file MultisampleResolveProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\MultisampleResolveProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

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
    private static void VerifyMultisampleResolve(
        nint queue,
        nint allocator)
    {
        const int rowPitch = D3D12.D3D12_TEXTURE_DATA_PITCH_ALIGNMENT;
        const uint renderTargetFlag = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        const uint colorFormat = (uint)DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;
        const uint readbackHeap = (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK;
        const uint renderTargetDescriptorKind = 20;
        const uint renderTargetHeapKind = (uint)D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
        const uint baseSubresource = 0;

        var destinationDescription = RasterTexture(
            width: 1,
            height: 1,
            flags: renderTargetFlag);

        var sourceDescription = destinationDescription;

        sourceDescription.SampleCount = 4;

        var wrongQuality = sourceDescription;

        wrongQuality.SampleQuality = 1;

        if (MultisampleColorPolicy.CanResolve(
                source: wrongQuality,
                sourceSubresource: baseSubresource,
                destination: destinationDescription,
                destinationSubresource: baseSubresource,
                format: colorFormat)
            || MultisampleColorPolicy.CanResolve(
                source: sourceDescription,
                sourceSubresource: baseSubresource,
                destination: destinationDescription,
                destinationSubresource: baseSubresource + 1,
                format: colorFormat)
            || !MultisampleColorPolicy.CanResolve(
                source: sourceDescription,
                sourceSubresource: baseSubresource,
                destination: destinationDescription,
                destinationSubresource: baseSubresource,
                format: colorFormat))
        {
            throw new InvalidOperationException(message: "Multisample resolve shape contract failed.");
        }

        if (!SupportsHostMultisampleColor(description: sourceDescription)
            || !SupportsHostTextureAccess(
                format: colorFormat,
                requiredSupport: D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_MULTISAMPLE_RESOLVE))
        {
            Console.WriteLine(value: "[graphics-probe] RGBA8 4x color resolve unavailable on this adapter.");

            return;
        }

        nint source = 0;
        nint destination = 0;
        nint list = 0;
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
                    output: &list),
                operation: "multisample guest command list");

            RequireHostObject(
                value: list,
                name: "multisample guest command list");

            var descriptorBytes =
                stackalloc byte[(int)DescriptorStride(kind: renderTargetHeapKind)];

            var descriptorHandle = (ulong)(nuint)descriptorBytes;
            var color = stackalloc float[] { 0, 1, 0, 1 };

            var clear = (delegate* unmanaged[Stdcall]<nint, ulong, float*, uint, RECT*, void>)
                Slot(
                    value: list,
                    index: GuestClearRenderTargetSlot);

            var resolve = (delegate* unmanaged[Stdcall]<nint, nint, uint, nint, uint, uint, void>)
                Slot(
                    value: list,
                    index: GuestResolveSubresourceSlot);

            RecordDescriptor(
                kind: renderTargetDescriptorKind,
                heapKind: renderTargetHeapKind,
                handle: descriptorHandle,
                resource: source,
                counter: 0,
                description: null,
                words: 0);

            clear(
                list,
                descriptorHandle,
                color,
                0,
                null);

            resolve(
                list,
                destination,
                baseSubresource,
                source,
                baseSubresource,
                colorFormat);

            if (GetResourceWriterQueue(resource: source) != 0 || GetResourceWriterQueue(resource: destination) != 0)
            {
                throw new InvalidOperationException(
                    message: "Multisample clear or resolve published before GPU submission.");
            }

            delegate* unmanaged[Stdcall]<nint, int> close = &CloseList;

            CheckHostResult(
                resultCode: close(list),
                operation: "close multisample guest command list");

            SubmitWithCommandMemory(
                queue: queue,
                list: list,
                hostList: Host(value: list));

            var output = ((ResourceObject*)destination)->HostResource;

            RequireHostObject(
                value: output,
                name: "multisample resolve destination");

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: rowPitch),
                    heapKind: readbackHeap,
                    state: CopyDestination,
                    output: &readback),
                operation: "multisample resolve readback");

            RequireHostObject(
                value: readback,
                name: "multisample resolve readback");

            using var consumer = AcquireUtilityContext(
                uploadBytes: 0,
                descriptorCount: 0);

            TransitionHostResource(
                list: consumer.List,
                resource: output,
                before: 0,
                after: CopySource);

            RecordHostTextureTransfer(
                list: consumer.List,
                texture: output,
                buffer: readback,
                bufferBytes: rowPitch,
                footprint: new HostTextureTransferFootprint(
                    Subresource: 0,
                    Format: colorFormat,
                    Width: 1,
                    Height: 1,
                    RowPitch: rowPitch,
                    Offset: 0),
                upload: false);

            TransitionHostResource(
                list: consumer.List,
                resource: output,
                before: CopySource,
                after: 0);

            consumer.SubmitAndWait(queue: queue);

            ReadOnlySpan<byte> expected = [0, 255, 0, 255];

            if (GetResourceWriterQueue(resource: source) != queue
                || GetResourceWriterQueue(resource: destination) != queue
                || !ReadRasterPixels(
                        readback: readback,
                        width: 1,
                        height: 1,
                        pitch: rowPitch)
                    .AsSpan()
                    .SequenceEqual(other: expected))
            {
                throw new InvalidOperationException(
                    message: "Multisample resolve readback or writer publication differs.");
            }

            Console.WriteLine(value: "[graphics-probe] Guest RGBA8 4x clear and ordered resolve passed GPU readback.");
        }
        finally
        {
            ReleaseHostObject(value: readback);
            ReleaseProbe(value: ref list);
            ReleaseProbe(value: ref destination);
            ReleaseProbe(value: ref source);
        }
    }
}
