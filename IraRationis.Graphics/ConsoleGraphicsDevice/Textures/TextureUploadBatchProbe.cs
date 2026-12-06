// /*
//  * @file TextureUploadBatchProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\TextureUploadBatchProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyTextureUploadBatch(
        nint queue)
    {
        const int rowPitch = 256;
        const int secondOffset = 512;
        const int readbackBytes = secondOffset + rowPitch;

        var firstFootprint = new HostTextureTransferFootprint(
            Subresource: 0,
            Format: 28,
            Width: 1,
            Height: 1,
            RowPitch: rowPitch,
            Offset: 0);

        var secondFootprint = firstFootprint with { Offset = secondOffset };

        nint first = 0, second = 0, readback = 0;

        try
        {
            var description = RasterTexture(
                width: 1,
                height: 1,
                flags: 0);

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: description,
                    heapKind: 1,
                    state: 0,
                    output: &first),
                operation: "first batched upload target");

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: description,
                    heapKind: 1,
                    state: 0,
                    output: &second),
                operation: "second batched upload target");

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: readbackBytes),
                    heapKind: 3,
                    state: CopyDestination,
                    output: &readback),
                operation: "batched upload readback");

            RequireHostObject(
                value: first,
                name: "first batched upload target");

            RequireHostObject(
                value: second,
                name: "second batched upload target");

            RequireHostObject(
                value: readback,
                name: "batched upload readback");

            using var firstUpload = AcquireUtilityContext(
                uploadBytes: rowPitch,
                descriptorCount: 0,
                versioned: true);

            using var secondUpload = AcquireUtilityContext(
                uploadBytes: rowPitch,
                descriptorCount: 0,
                versioned: true);

            using var replacement = AcquireUtilityContext(
                uploadBytes: rowPitch,
                descriptorCount: 0,
                versioned: true);

            using var ordered = new OrderedTextureUploads(
                queue: queue,
                batchIndependentUploads: true);

            RecordTextureUploadProbe(
                utility: firstUpload,
                target: first,
                footprint: firstFootprint,
                pixel: [16, 32, 48, 64]);

            RecordTextureUploadProbe(
                utility: secondUpload,
                target: second,
                footprint: firstFootprint,
                pixel: [80, 96, 112, 128]);

            RecordTextureUploadProbe(
                utility: replacement,
                target: first,
                footprint: firstFootprint,
                pixel: [144, 160, 176, 192]);

            var previousSavings = Interlocked.Read(location: ref _textureUploadSubmitsSaved);

            ordered.Submit(
                context: firstUpload,
                destination: first);

            ordered.Submit(
                context: secondUpload,
                destination: second);

            ordered.Submit(
                context: replacement,
                destination: first);

            ordered.SubmitBeforeConsumer();

            using var consumer = AcquireUtilityContext(
                uploadBytes: 0,
                descriptorCount: 0);

            TransitionHostResource(
                list: consumer.List,
                resource: first,
                before: 0,
                after: CopySource);

            TransitionHostResource(
                list: consumer.List,
                resource: second,
                before: 0,
                after: CopySource);

            RecordHostTextureTransfer(
                list: consumer.List,
                texture: first,
                buffer: readback,
                bufferBytes: readbackBytes,
                footprint: firstFootprint,
                upload: false);

            RecordHostTextureTransfer(
                list: consumer.List,
                texture: second,
                buffer: readback,
                bufferBytes: readbackBytes,
                footprint: secondFootprint,
                upload: false);

            consumer.SubmitAndWait(queue: queue);
            ordered.CompleteAfterFence();

            var pixels = ReadRasterPixels(
                readback: readback,
                width: 1,
                height: 3,
                pitch: rowPitch);

            if (Interlocked.Read(location: ref _textureUploadSubmitsSaved) != previousSavings + 1
                || !pixels
                    .AsSpan(
                        start: 0,
                        length: 4)
                    .SequenceEqual(other: new byte[] { 144, 160, 176, 192 })
                || !pixels
                    .AsSpan(
                        start: 8,
                        length: 4)
                    .SequenceEqual(other: new byte[] { 80, 96, 112, 128 }))
            {
                throw new InvalidOperationException(
                    message: "Batched texture upload readback or repeated-target order failed.");
            }

            Console.WriteLine(
                value:
                "[graphics-probe] Batched texture upload GPU readback passed (independent targets and repeated-target order).");
        }
        finally
        {
            ReleaseHostObject(value: readback);
            ReleaseHostObject(value: second);
            ReleaseHostObject(value: first);
        }
    }

    private static void RecordTextureUploadProbe(
        UtilityContext utility,
        nint target,
        HostTextureTransferFootprint footprint,
        ReadOnlySpan<byte> pixel)
    {
        var bytes = new byte[footprint.RowPitch];
        pixel.CopyTo(destination: bytes);
        utility.PrepareVersionedUpload(data: bytes);

        TransitionHostResource(
            list: utility.List,
            resource: target,
            before: 0,
            after: CopyDestination);

        RecordHostTextureTransfer(
            list: utility.List,
            texture: target,
            buffer: utility.Upload,
            bufferBytes: (ulong)bytes.Length,
            footprint: footprint,
            upload: true);

        TransitionHostResource(
            list: utility.List,
            resource: target,
            before: CopyDestination,
            after: 0);
    }
}
