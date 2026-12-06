// /*
//  * @file GpuTextureCopyProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\GpuTextureCopyProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file GpuTextureCopyProbe.cs
 * @description Verifies GPU texture copy readback and writer publication using authored pixels.
 * @author Damon William
 * @date 2026-11-29
 */

using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyGpuTextureCopy(
        nint queue)
    {
        const int rowPitch = D3D12.D3D12_TEXTURE_DATA_PITCH_ALIGNMENT;
        const uint renderTargetFlag = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        const uint colorFormat = (uint)DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;

        var footprint = new HostTextureTransferFootprint(
            Subresource: 0,
            Format: colorFormat,
            Width: 1,
            Height: 1,
            RowPitch: rowPitch,
            Offset: 0);

        var description = RasterTexture(
            width: 1,
            height: 1,
            flags: renderTargetFlag);

        ReadOnlySpan<byte> expected = [32, 96, 160, 224];
        nint source = 0;
        nint destination = 0;
        nint readback = 0;

        try
        {
            source = CreateTransferProbeResource(description: description);
            destination = CreateTransferProbeResource(description: description);

            CheckHostResult(
                resultCode: MaterializeHostResource(
                    value: source,
                    host: out var sourceHost),
                operation: "materialize GPU texture copy source");

            RequireHostObject(
                value: sourceHost,
                name: "GPU texture copy source");

            using var producer = AcquireUtilityContext(
                uploadBytes: rowPitch,
                descriptorCount: 0,
                versioned: true);

            RecordTextureUploadProbe(
                utility: producer,
                target: sourceHost,
                footprint: footprint,
                pixel: expected);

            producer.SubmitAndWait(queue: queue);

            MarkGpuWrite(
                resource: source,
                queue: queue);

            var transfer = new GpuTextureTransfer(
                Source: source,
                SourceGeneration: ((ResourceObject*)source)->Generation,
                Destination: destination,
                DestinationGeneration: ((ResourceObject*)destination)->Generation);

            ExecuteDeferredCopy(
                copy: new DeferredCopy(
                    Destination: 0,
                    Source: 0,
                    Size: 0,
                    GpuTexture: transfer),
                queue: queue);

            var output = ((ResourceObject*)destination)->HostResource;

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: rowPitch),
                    heapKind: (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK,
                    state: CopyDestination,
                    output: &readback),
                operation: "GPU texture copy readback");

            RequireHostObject(
                value: readback,
                name: "GPU texture copy readback");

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
                footprint: footprint,
                upload: false);

            TransitionHostResource(
                list: consumer.List,
                resource: output,
                before: CopySource,
                after: 0);

            consumer.SubmitAndWait(queue: queue);

            if (GetResourceWriterQueue(resource: destination) != queue
                || !ReadRasterPixels(
                        readback: readback,
                        width: 1,
                        height: 1,
                        pitch: rowPitch)
                    .AsSpan()
                    .SequenceEqual(other: expected))
            {
                throw new InvalidOperationException(message: "GPU texture copy bytes or destination writer differ.");
            }

            Console.WriteLine(
                value: "[graphics-probe] Ordered GPU texture copy readback and writer publication passed.");
        }
        finally
        {
            ReleaseHostObject(value: readback);
            ReleaseProbe(value: ref destination);
            ReleaseProbe(value: ref source);
        }
    }
}
