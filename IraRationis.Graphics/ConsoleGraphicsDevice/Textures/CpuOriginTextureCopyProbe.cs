// /*
//  * @file CpuOriginTextureCopyProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\CpuOriginTextureCopyProbe.cs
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
    private static void VerifyCpuOriginTextureCopy(
        nint queue,
        nint allocator)
    {
        const int width = 64;
        const int height = 3;
        const int pitch = D3D12.D3D12_TEXTURE_DATA_PITCH_ALIGNMENT;

        var sourceDescription = RasterTexture(
            width: width,
            height: height,
            flags: 0);

        sourceDescription.Layout = 1;

        var destinationDescription = RasterTexture(
            width: width,
            height: height,
            flags: 1);

        if (!TryPlanTextureTexture(
                description: sourceDescription,
                plan: out var plan)
            || plan == null
            || !TryGetDirectLinearUploadRange(
                plan: plan,
                sourceOffset: out var offset)
            || plan.Bytes != pitch * height)
        {
            throw new InvalidOperationException(message: "CPU-origin texture fixture layout unavailable.");
        }

        var expected = new byte[pitch * height];
        new Random(Seed: 137).NextBytes(buffer: expected);
        nint source = 0, destination = 0, list = 0, readback = 0;
        var rejected = new List<nint>();

        try
        {
            source = CreateCleanConsoleLinearProbeResource(
                description: sourceDescription,
                rejectedBackings: rejected,
                maximumAttempts: 32);

            destination = CreateTransferProbeResource(description: destinationDescription);
            var input = (ResourceObject*)source;

            expected
                .AsSpan()
                .CopyTo(
                    destination: new Span<byte>(
                        pointer: (void*)(nuint)(input->Address + offset),
                        length: expected.Length));

            var listId = HostListId;

            CheckHostResult(
                resultCode: NewList(
                    nodes: 0,
                    kind: 0,
                    allocator: allocator,
                    pipeline: 0,
                    iid: &listId,
                    output: &list),
                operation: "CPU-origin texture copy list");

            RequireHostObject(
                value: list,
                name: "CPU-origin texture copy list");

            if (!TryRecordWholeGpuTextureCopy(
                    self: list,
                    destination: destination,
                    source: source)
                || GetResourceWriterQueue(resource: destination) != 0)
            {
                throw new InvalidOperationException(message: "CPU-origin copy not recorded or prematurely published.");
            }

            var close = (delegate* unmanaged[Stdcall]<nint, int>)&CloseList;

            CheckHostResult(
                resultCode: close(list),
                operation: "close CPU-origin texture copy list");

            SubmitWithCommandMemory(
                queue: queue,
                list: list,
                hostList: Host(value: list));

            var output = ((ResourceObject*)destination)->HostResource;

            RequireHostObject(
                value: output,
                name: "CPU-origin texture copy output");

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: (ulong)expected.Length),
                    heapKind: (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK,
                    state: CopyDestination,
                    output: &readback),
                operation: "CPU-origin readback");

            RequireHostObject(
                value: readback,
                name: "CPU-origin readback");

            var footprint = new HostTextureTransferFootprint(
                Subresource: 0,
                Format: HostTextureViewFormats.Rgba8Unorm,
                Width: width,
                Height: height,
                RowPitch: pitch,
                Offset: 0);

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
                bufferBytes: (ulong)expected.Length,
                footprint: footprint,
                upload: false);

            TransitionHostResource(
                list: consumer.List,
                resource: output,
                before: CopySource,
                after: 0);

            consumer.SubmitAndWait(queue: queue);

            if (GetResourceWriterQueue(resource: source) != 0
                || GetResourceWriterQueue(resource: destination) != queue
                || !ReadRasterPixels(
                        readback: readback,
                        width: width,
                        height: height,
                        pitch: pitch)
                    .AsSpan()
                    .SequenceEqual(other: expected))
            {
                throw new InvalidOperationException(message: "CPU-origin copy readback or publication differs.");
            }

            Console.WriteLine(
                value: "[graphics-probe] Explicit CPU-origin texture copy GPU readback and publication passed.");
        }
        finally
        {
            ReleaseHostObject(value: readback);
            ReleaseProbe(value: ref list);
            ReleaseProbe(value: ref destination);
            ReleaseProbe(value: ref source);

            foreach (var candidate in rejected)
            {
                var value = candidate;
                ReleaseProbe(value: ref value);
            }
        }
    }
}
