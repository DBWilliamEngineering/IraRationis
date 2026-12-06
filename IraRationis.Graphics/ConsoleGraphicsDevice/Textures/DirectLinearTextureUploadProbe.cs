// /*
//  * @file DirectLinearTextureUploadProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\DirectLinearTextureUploadProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file DirectLinearTextureUploadProbe.cs
 * @description Checks direct upload eligibility and verifies the resulting pixels on the host GPU.
 * @author Damon William
 * @date 2026-11-29
 */

using System.Collections.Immutable;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyDirectLinearTextureUpload(
        nint queue)
    {
        const int width = 64;
        const int height = 3;
        const uint rowPitch = D3D12.D3D12_TEXTURE_DATA_PITCH_ALIGNMENT;
        const int pixelSeed = 71;
        const uint format = HostTextureViewFormats.Rgba8Unorm;

        var description = RasterTexture(
            width: width,
            height: height,
            flags: 0);

        var guestDescription = description;
        guestDescription.Layout = (uint)D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_ROW_MAJOR;

        if (!TryPlanTextureTexture(
                description: guestDescription,
                plan: out var plan)
            || plan is null
            || !TryGetDirectLinearUploadRange(
                plan: plan,
                sourceOffset: out var offset)
            || plan.Bytes != rowPitch * height)
        {
            throw new InvalidOperationException(message: "Direct linear texture upload rejected a matching pitch.");
        }

        guestDescription.Width--;

        if (!TryPlanTextureTexture(
                description: guestDescription,
                plan: out var padded)
            || padded is null
            || TryGetDirectLinearUploadRange(
                plan: padded,
                sourceOffset: out var _))
        {
            throw new InvalidOperationException(
                message: "Direct linear texture upload accepted an incompatible pitch.");
        }

        var guest = new byte[(int)plan.Layout.Size];

        var activePixels = guest.AsSpan(
            start: (int)offset,
            length: (int)plan.Bytes);

        new Random(Seed: pixelSeed).NextBytes(buffer: activePixels);

        using var utility = AcquireTextureUploadContext(requestedBytes: plan.Bytes);

        fixed (byte* address = guest)
        {
            if (CaptureDirectLinearTextureUpload(
                    utility: utility,
                    plan: plan,
                    address: (nuint)address,
                    offset: offset,
                    expectedBacking: default(ImmutableArray<(ulong SectionId, ulong ByteOffset, ulong ByteLength)>),
                    failure: out var failure)
                != MappedTextureSnapshotStatus.Captured)
            {
                throw new InvalidOperationException(
                    message: $"Direct linear texture upload could not read owned pixels. {failure}");
            }
        }

        var footprint = new HostTextureTransferFootprint(
            Subresource: 0,
            Format: format,
            Width: width,
            Height: height,
            RowPitch: rowPitch,
            Offset: 0);

        VerifyHostTextureRoundTrip(
            queue: queue,
            description: description,
            footprints: [footprint],
            expected: activePixels,
            utility: utility,
            deferUpload: false);

        Console.WriteLine(value: "[graphics-probe] Direct linear texture upload GPU readback and pitch checks passed.");
    }
}
