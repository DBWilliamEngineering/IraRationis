// SPDX-License-Identifier: GPL-3.0-or-later

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyCpuOriginTextureCopy(nint queue, nint allocator)
    {
        const int width = 64;
        const int height = 3;
        const int pitch = D3D12.D3D12_TEXTURE_DATA_PITCH_ALIGNMENT;
        var sourceDescription = RasterTexture(width, height, 0);
        sourceDescription.Layout = 1;
        var destinationDescription = RasterTexture(width, height, 1);
        if (!TryPlanTextureTexture(sourceDescription, out var plan) || plan == null ||
            !TryGetDirectLinearUploadRange(plan, out var offset) || plan.Bytes != pitch * height)
        {
            throw new InvalidOperationException("CPU-origin texture fixture layout unavailable.");
        }

        var expected = new byte[pitch * height];
        new Random(137).NextBytes(expected);
        nint source = 0, destination = 0, list = 0, readback = 0;
        var rejected = new List<nint>();

        try
        {
            source = CreateCleanConsoleLinearProbeResource(sourceDescription, rejected, 32);
            destination = CreateTransferProbeResource(destinationDescription);
            var input = (ResourceObject*)source;
            expected.AsSpan().CopyTo(new Span<byte>((void*)(nuint)(input->Address + offset), expected.Length));
            var listId = HostListId;
            CheckHostResult(NewList(0, 0, allocator, 0, &listId, &list), "CPU-origin texture copy list");
            RequireHostObject(list, "CPU-origin texture copy list");
            if (!TryRecordWholeGpuTextureCopy(list, destination, source) || GetResourceWriterQueue(destination) != 0)
            {
                throw new InvalidOperationException("CPU-origin copy not recorded or prematurely published.");
            }

            var close = (delegate* unmanaged[Stdcall]<nint, int>)&CloseList;
            CheckHostResult(close(list), "close CPU-origin texture copy list");
            SubmitWithCommandMemory(queue, list, Host(list));
            var output = ((ResourceObject*)destination)->HostResource;
            RequireHostObject(output, "CPU-origin texture copy output");
            CheckHostResult(CreateHostResource(HostBufferDescription((ulong)expected.Length),
                (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK, CopyDestination, &readback), "CPU-origin readback");
            RequireHostObject(readback, "CPU-origin readback");
            var footprint = new HostTextureTransferFootprint(0, HostTextureViewFormats.Rgba8Unorm, width, height, pitch, 0);
            using var consumer = AcquireUtilityContext(0, 0);
            TransitionHostResource(consumer.List, output, 0, CopySource);
            RecordHostTextureTransfer(consumer.List, output, readback, (ulong)expected.Length, footprint, false);
            TransitionHostResource(consumer.List, output, CopySource, 0);
            consumer.SubmitAndWait(queue);

            if (GetResourceWriterQueue(source) != 0 || GetResourceWriterQueue(destination) != queue ||
                !ReadRasterPixels(readback, width, height, pitch).AsSpan().SequenceEqual(expected))
            {
                throw new InvalidOperationException("CPU-origin copy readback or publication differs.");
            }

            Console.WriteLine("[graphics-probe] Explicit CPU-origin texture copy GPU readback and publication passed.");
        }
        finally
        {
            ReleaseHostObject(readback);
            ReleaseProbe(ref list);
            ReleaseProbe(ref destination);
            ReleaseProbe(ref source);
            foreach (var candidate in rejected)
            {
                var value = candidate;
                ReleaseProbe(ref value);
            }
        }
    }
}
