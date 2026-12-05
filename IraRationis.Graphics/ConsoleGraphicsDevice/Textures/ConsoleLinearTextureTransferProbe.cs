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
    private static void VerifyConsoleLinearTextureTransfer(nint queue)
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
        var rejectedBackings = new List<nint>(2 * maximumFixtureAttempts);
        nint buffer = 0, texture = 0, list = 0;

        try
        {
            buffer = CreateCleanConsoleLinearProbeResource(HostBufferDescription(bufferBytes),
                rejectedBackings, maximumFixtureAttempts);
            texture = CreateCleanConsoleLinearProbeResource(description, rejectedBackings, maximumFixtureAttempts);

            if (rejectedBackings.Count != 0)
            {
                Console.WriteLine($"[graphics-probe] Scarlett linear fixture avoided {rejectedBackings.Count} " +
                                  "previously GPU-writable backing ranges; production policy unchanged.");
            }

            list = (nint)NativeMemory.AllocZeroed(0x980);

            if (list == 0)
            {
                throw new OutOfMemoryException("Scarlett linear copy fixture list allocation failed.");
            }

            ((GraphicsObjectHeader*)list)->Table = _listNew;
            LiveObjects[list] = _listNew;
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
            var pixels = new Span<byte>((void*)(nuint)((ResourceObject*)texture)->Address, activeBytes);
            var bytes = new Span<byte>((void*)(nuint)((ResourceObject*)buffer)->Address, bufferBytes);
            pixels.Fill(0xCD);
            bytes.Fill(0xCE);

            for (var index = 0; index < activeBytes; index++)
            {
                bytes[index] = (byte)(index * 17 + index / rowPitch);
            }

            if (TryRecordConsoleLinearTextureTransfer(list, (nint)(&destination), 0, 0, 0, (nint)(&wrong), 0) ||
                !TryRecordConsoleLinearTextureTransfer(list, (nint)(&destination), 0, 0, 0, (nint)(&source), 0) ||
                !TryRecordConsoleLinearTextureTransfer(list, (nint)(&readback), 0, 0, 0, (nint)(&destination), 0) ||
                StateFor(list).MemoryBoundaries is not [{ Copy: { } first }, { Copy: { } second }] ||
                pixels.IndexOfAnyExcept((byte)0xCD) >= 0)
            {
                throw new InvalidOperationException("Scarlett linear copy admission or deferred ordering failed.");
            }

            bytes[17] = 0x42;
            ExecuteDeferredCopy(first);
            ExecuteDeferredCopy(second);

            if (!pixels.SequenceEqual(bytes[..activeBytes]) ||
                !bytes[(2 * activeBytes)..].SequenceEqual(pixels) ||
                bytes.Slice(activeBytes, activeBytes).IndexOfAnyExcept((byte)0xCE) >= 0)
            {
                throw new InvalidOperationException("Scarlett linear upload/readback bytes or padding differ.");
            }

            // Exercise an explicit source box, padded rows and nonzero placement using
            // the same production path. The untouched destination pixels must survive.
            ReleaseCommandState(list);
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
                bytes[index] = (byte)(index * 29 + index / rowPitch);
            }

            if (!TryRecordConsoleLinearTextureTransfer(list, (nint)(&destination), targetX, targetY, 0,
                    (nint)(&padded), (nint)(&region)) ||
                StateFor(list).MemoryBoundaries is not [{ Copy: { } partial }] ||
                !pixels.SequenceEqual(expected))
            {
                throw new InvalidOperationException("Scarlett padded region recording failed.");
            }

            ExecuteDeferredCopy(partial);

            for (var row = 0; row < 7; row++)
            {
                var inputOffset = activeBytes + (5 + row) * 2 * rowPitch + 3 * 4;
                var outputOffset = (targetY + row) * rowPitch + targetX * 4;
                bytes.Slice(inputOffset, copiedRowBytes).CopyTo(expected.AsSpan(outputOffset, copiedRowBytes));
            }

            if (!pixels.SequenceEqual(expected))
            {
                throw new InvalidOperationException("Scarlett padded source region or untouched pixels differ.");
            }

            if (!TryPlanTextureTexture(description, out var plan) || plan == null || plan.Bytes != activeBytes)
            {
                throw new InvalidOperationException("Scarlett linear texture upload layout differs from the copy.");
            }

            using var utility = AcquireTextureUploadContext(activeBytes);

            if (!PrepareGuestTextureUpload(utility, plan, (ResourceObject*)texture, false, out _, out _))
            {
                throw new InvalidOperationException("Scarlett copied texture could not prepare a host upload.");
            }

            var hostDescription = description;
            hostDescription.Layout = 0;
            hostDescription.Flags = 0;
            HostTextureTransferFootprint[] footprints = [new(0, format, width, height, rowPitch, 0)];
            VerifyHostTextureRoundTrip(queue, hostDescription, footprints, expected, utility, false);
        }
        finally
        {
            if (list != 0)
            {
                ReleaseCommandState(list);
                _ = LiveObjects.TryRemove(list, out _);
                NativeMemory.Free((void*)list);
            }

            ReleaseProbe(ref texture);
            ReleaseProbe(ref buffer);

            foreach (var rejected in rejectedBackings)
            {
                var resource = rejected;
                ReleaseProbe(ref resource);
            }
        }

        Console.WriteLine(
            "[graphics-probe] Scarlett explicit-linear 64x128 copy, deferred bytes, padded partial region, CPU readback and GPU visibility passed.");
    }

    private static nint CreateCleanConsoleLinearProbeResource(ResourceDescription description,
        List<nint> rejectedBackings, int maximumAttempts)
    {
        if (!ResourceFootprint(description, out var footprint))
        {
            throw new InvalidOperationException("Scarlett linear fixture footprint unavailable.");
        }

        for (var attempt = 0; attempt < maximumAttempts; attempt++)
        {
            var candidate = CreateTransferProbeResource(description);

            try
            {
                var resource = (ResourceObject*)candidate;
                var bytes = description.Dimension == 1 ? description.Width : footprint.Size;
                bool overlaps;

                lock (GpuWritableBackingGate)
                {
                    if (_gpuWritableBackingHistoryIncomplete)
                    {
                        throw new InvalidOperationException(
                            "Scarlett linear fixture: GPU-writable backing history is incomplete.");
                    }

                    overlaps = HasGpuWritableBackingOverlap(resource->Address, bytes);
                }

                if (!overlaps)
                {
                    var accepted = candidate;
                    candidate = 0;

                    return accepted;
                }

                rejectedBackings.Add(candidate);
                candidate = 0;
            }
            finally
            {
                ReleaseProbe(ref candidate);
            }
        }

        throw new InvalidOperationException($"Scarlett linear fixture: all {maximumAttempts} candidate " +
                                            "addresses overlap the conservative GPU-writable backing history.");
    }
}
