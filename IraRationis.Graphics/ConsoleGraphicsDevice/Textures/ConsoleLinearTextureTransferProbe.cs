// /*
//  * @file ConsoleLinearTextureTransferProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\ConsoleLinearTextureTransferProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file ConsoleLinearTextureTransferProbe.cs
 * @description Exercises the captured Scarlett copy geometry and ordered CPU-to-GPU visibility.
 * @author Damon William
 * @date 2026-12-03
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Runtime.InteropServices;
using IraRationis.Graphics.Device.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyConsoleLinearTextureTransfer(
        nint queue)
    {
        const int width = 64;
        const int height = 128;
        const int rowPitch = width * 4;
        const int activeBytes = rowPitch * height;
        const int bufferBytes = 3 * activeBytes;
        const uint format = 28;

        var description = new ResourceDescription
        {
            Dimension = 3, Width = width, Height = height, DepthOrArraySize = 1,
            MipLevels = 1, Format = format, SampleCount = 1,
            Layout = ScarlettExplicitLinearLayout, Flags = ScarlettLinearAllocationFlags
        };

        const int maximumFixtureAttempts = 64;

        // The production history survives resource release. Hold rejected fixture
        // allocations until this probe ends so the allocator cannot return them again.
        var rejectedBackings = new List<nint>(capacity: 2 * maximumFixtureAttempts);
        nint buffer = 0, texture = 0, list = 0;

        try
        {
            buffer = CreateCleanConsoleLinearProbeResource(
                description: HostBufferDescription(bytes: bufferBytes),
                rejectedBackings: rejectedBackings,
                maximumAttempts: maximumFixtureAttempts);

            texture = CreateCleanConsoleLinearProbeResource(
                description: description,
                rejectedBackings: rejectedBackings,
                maximumAttempts: maximumFixtureAttempts);

            if (rejectedBackings.Count != 0)
            {
                Console.WriteLine(
                    value: $"[graphics-probe] Scarlett linear fixture avoided {rejectedBackings.Count} "
                    + "previously GPU-writable backing ranges; production policy unchanged.");
            }

            list = (nint)NativeMemory.AllocZeroed(byteCount: 0x980);

            if (list == 0)
            {
                throw new OutOfMemoryException(message: "Scarlett linear copy fixture list allocation failed.");
            }

            ((GraphicsObjectHeader*)list)->Table = _listNew;
            LiveObjects[key: list] = _listNew;

            var source = new LinearCopyLocation
            {
                Resource = buffer, Kind = CopyPlacedFootprintLocation, Format = format,
                Width = width, Height = height, Depth = 1, Pitch = rowPitch
            };

            var destination = new LinearCopyLocation { Resource = texture, SubresourceIndex = 0 };
            var readback = source;
            readback.Offset = 2 * activeBytes;
            var wrong = source;
            wrong.Pitch = 128;

            var pixels = new Span<byte>(
                pointer: (void*)(nuint)((ResourceObject*)texture)->Address,
                length: activeBytes);

            var bytes = new Span<byte>(
                pointer: (void*)(nuint)((ResourceObject*)buffer)->Address,
                length: bufferBytes);

            pixels.Fill(value: 0xCD);
            bytes.Fill(value: 0xCE);

            for (var index = 0; index < activeBytes; index++)
            {
                bytes[index: index] = (byte)(index * 17 + index / rowPitch);
            }

            if (TryRecordConsoleLinearTextureTransfer(
                    self: list,
                    destination: (nint)(&destination),
                    x: 0,
                    y: 0,
                    z: 0,
                    source: (nint)(&wrong),
                    box: 0)
                || !TryRecordConsoleLinearTextureTransfer(
                    self: list,
                    destination: (nint)(&destination),
                    x: 0,
                    y: 0,
                    z: 0,
                    source: (nint)(&source),
                    box: 0)
                || !TryRecordConsoleLinearTextureTransfer(
                    self: list,
                    destination: (nint)(&readback),
                    x: 0,
                    y: 0,
                    z: 0,
                    source: (nint)(&destination),
                    box: 0)
                || StateFor(self: list)
                    .MemoryBoundaries is not [{ Copy: { } first }, { Copy: { } second }]
                || pixels.IndexOfAnyExcept(value: (byte)0xCD) >= 0)
            {
                throw new InvalidOperationException(
                    message: "Scarlett linear copy admission or deferred ordering failed.");
            }

            bytes[index: 17] = 0x42;
            ExecuteDeferredCopy(copy: first);
            ExecuteDeferredCopy(copy: second);

            if (!pixels.SequenceEqual(other: bytes[..activeBytes])
                || !bytes[(2 * activeBytes)..]
                    .SequenceEqual(other: pixels)
                || bytes
                    .Slice(
                        start: activeBytes,
                        length: activeBytes)
                    .IndexOfAnyExcept(value: (byte)0xCE)
                >= 0)
            {
                throw new InvalidOperationException(
                    message: "Scarlett linear upload/readback bytes or padding differ.");
            }

            // Exercise an explicit source box, padded rows and nonzero placement using
            // the same production path. The untouched destination pixels must survive.
            ReleaseCommandState(self: list);
            var expected = pixels.ToArray();
            var padded = source;
            padded.Offset = activeBytes;
            padded.Pitch = 2 * rowPitch;
            var region = new LinearCopyBox { Left = 3, Top = 5, Right = 15, Bottom = 12, Back = 1 };
            const int targetX = 17;
            const int targetY = 19;
            const int copiedRowBytes = 12 * 4;

            for (var index = activeBytes; index < bufferBytes; index++)
            {
                bytes[index: index] = (byte)(index * 29 + index / rowPitch);
            }

            if (!TryRecordConsoleLinearTextureTransfer(
                    self: list,
                    destination: (nint)(&destination),
                    x: targetX,
                    y: targetY,
                    z: 0,
                    source: (nint)(&padded),
                    box: (nint)(&region))
                || StateFor(self: list)
                    .MemoryBoundaries is not [{ Copy: { } partial }]
                || !pixels.SequenceEqual(other: expected))
            {
                throw new InvalidOperationException(message: "Scarlett padded region recording failed.");
            }

            ExecuteDeferredCopy(copy: partial);

            for (var row = 0; row < 7; row++)
            {
                var inputOffset = activeBytes + (5 + row) * 2 * rowPitch + 3 * 4;
                var outputOffset = (targetY + row) * rowPitch + targetX * 4;

                bytes
                    .Slice(
                        start: inputOffset,
                        length: copiedRowBytes)
                    .CopyTo(
                        destination: expected.AsSpan(
                            start: outputOffset,
                            length: copiedRowBytes));
            }

            if (!pixels.SequenceEqual(other: expected))
            {
                throw new InvalidOperationException(
                    message: "Scarlett padded source region or untouched pixels differ.");
            }

            if (!TryPlanTextureTexture(
                    description: description,
                    plan: out var plan)
                || plan == null
                || plan.Bytes != activeBytes)
            {
                throw new InvalidOperationException(
                    message: "Scarlett linear texture upload layout differs from the copy.");
            }

            using var utility = AcquireTextureUploadContext(requestedBytes: activeBytes);

            if (!PrepareGuestTextureUpload(
                    utility: utility,
                    plan: plan,
                    resource: (ResourceObject*)texture,
                    allowUnorderedAccess: false,
                    direct: out var _,
                    failure: out var _))
            {
                throw new InvalidOperationException(
                    message: "Scarlett copied texture could not prepare a host upload.");
            }

            var hostDescription = description;
            hostDescription.Layout = 0;
            hostDescription.Flags = 0;

            HostTextureTransferFootprint[] footprints =
            [
                new(
                    Subresource: 0,
                    Format: format,
                    Width: width,
                    Height: height,
                    RowPitch: rowPitch,
                    Offset: 0)
            ];

            VerifyHostTextureRoundTrip(
                queue: queue,
                description: hostDescription,
                footprints: footprints,
                expected: expected,
                utility: utility,
                deferUpload: false);
        }
        finally
        {
            if (list != 0)
            {
                ReleaseCommandState(self: list);

                _ = LiveObjects.TryRemove(
                    key: list,
                    value: out var _);

                NativeMemory.Free(ptr: (void*)list);
            }

            ReleaseProbe(value: ref texture);
            ReleaseProbe(value: ref buffer);

            foreach (var rejected in rejectedBackings)
            {
                var resource = rejected;
                ReleaseProbe(value: ref resource);
            }
        }

        Console.WriteLine(
            value:
            "[graphics-probe] Scarlett explicit-linear 64x128 copy, deferred bytes, padded partial region, CPU readback and GPU visibility passed.");
    }

    private static nint CreateCleanConsoleLinearProbeResource(
        ResourceDescription description,
        List<nint> rejectedBackings,
        int maximumAttempts)
    {
        if (!ResourceFootprint(
                description: description,
                info: out var footprint))
        {
            throw new InvalidOperationException(message: "Scarlett linear fixture footprint unavailable.");
        }

        for (var attempt = 0; attempt < maximumAttempts; attempt++)
        {
            var candidate = CreateTransferProbeResource(description: description);

            try
            {
                var resource = (ResourceObject*)candidate;

                var bytes = description.Dimension == 1
                    ? description.Width
                    : footprint.Size;

                bool overlaps;

                lock (GpuWritableBackingGate)
                {
                    if (_gpuWritableBackingHistoryIncomplete)
                    {
                        throw new InvalidOperationException(
                            message: "Scarlett linear fixture: GPU-writable backing history is incomplete.");
                    }

                    overlaps = HasGpuWritableBackingOverlap(
                        address: resource->Address,
                        bytes: bytes);
                }

                if (!overlaps)
                {
                    var accepted = candidate;
                    candidate = 0;

                    return accepted;
                }

                rejectedBackings.Add(item: candidate);
                candidate = 0;
            }
            finally
            {
                ReleaseProbe(value: ref candidate);
            }
        }

        throw new InvalidOperationException(
            message: $"Scarlett linear fixture: all {maximumAttempts} candidate "
            + "addresses overlap the conservative GPU-writable backing history.");
    }
}
