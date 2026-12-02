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
    private static void VerifyGpuTextureCopy(nint queue)
    {
        const int rowPitch = D3D12.D3D12_TEXTURE_DATA_PITCH_ALIGNMENT;
        const uint renderTargetFlag = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        const uint colorFormat = (uint)DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;
        var footprint = new HostTextureTransferFootprint(0, colorFormat, 1, 1, rowPitch, 0);
        var description = RasterTexture(1, 1, renderTargetFlag);
        ReadOnlySpan<byte> expected = [32, 96, 160, 224];
        nint source = 0;
        nint destination = 0;
        nint readback = 0;

        try
        {
            source = CreateTransferProbeResource(description);
            destination = CreateTransferProbeResource(description);

            CheckHostResult(MaterializeHostResource(source, out var sourceHost), "materialize GPU texture copy source");
            RequireHostObject(sourceHost, "GPU texture copy source");

            using var producer = AcquireUtilityContext(rowPitch, 0, true);

            RecordTextureUploadProbe(producer, sourceHost, footprint, expected);
            producer.SubmitAndWait(queue);
            MarkGpuWrite(source, queue);

            var transfer = new GpuTextureTransfer(source, ((ResourceObject*)source)->Generation, destination,
                ((ResourceObject*)destination)->Generation);

            ExecuteDeferredCopy(new DeferredCopy(0, 0, 0, GpuTexture: transfer), queue);

            var output = ((ResourceObject*)destination)->HostResource;

            CheckHostResult(CreateHostResource(HostBufferDescription(rowPitch),
                    (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK, CopyDestination, &readback),
                "GPU texture copy readback");
            RequireHostObject(readback, "GPU texture copy readback");

            using var consumer = AcquireUtilityContext(0, 0);

            TransitionHostResource(consumer.List, output, 0, CopySource);
            RecordHostTextureTransfer(consumer.List, output, readback, rowPitch, footprint, false);
            TransitionHostResource(consumer.List, output, CopySource, 0);
            consumer.SubmitAndWait(queue);

            if (GetResourceWriterQueue(destination) != queue || !ReadRasterPixels(readback, 1, 1, rowPitch).AsSpan()
                    .SequenceEqual(expected))
            {
                throw new InvalidOperationException("GPU texture copy bytes or destination writer differ.");
            }

            Console.WriteLine("[graphics-probe] Ordered GPU texture copy readback and writer publication passed.");
        }
        finally
        {
            ReleaseHostObject(readback);
            ReleaseProbe(ref destination);
            ReleaseProbe(ref source);
        }
    }
}
