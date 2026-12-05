/*
 * @file DirectLinearTextureUploadProbe.cs
 * @description Checks direct upload eligibility and verifies the resulting pixels on the host GPU.
 * @author Damon William
 * @date 2026-11-29
 */

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyDirectLinearTextureUpload(nint queue)
    {
        const int width = 64;
        const int height = 3;
        const uint rowPitch = D3D12.D3D12_TEXTURE_DATA_PITCH_ALIGNMENT;
        const int pixelSeed = 71;
        const uint format = HostTextureViewFormats.Rgba8Unorm;
        var description = RasterTexture(width, height, 0);
        var guestDescription = description;
        guestDescription.Layout = (uint)D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_ROW_MAJOR;

        if (!TryPlanTextureTexture(guestDescription, out var plan) || plan is null ||
            !TryGetDirectLinearUploadRange(plan, out var offset) || plan.Bytes != rowPitch * height)
        {
            throw new InvalidOperationException("Direct linear texture upload rejected a matching pitch.");
        }

        guestDescription.Width--;

        if (!TryPlanTextureTexture(guestDescription, out var padded) || padded is null ||
            TryGetDirectLinearUploadRange(padded, out _))
        {
            throw new InvalidOperationException("Direct linear texture upload accepted an incompatible pitch.");
        }

        var guest = new byte[(int)plan.Layout.Size];
        var activePixels = guest.AsSpan((int)offset, (int)plan.Bytes);

        new Random(pixelSeed).NextBytes(activePixels);

        using var utility = AcquireTextureUploadContext(plan.Bytes);

        fixed (byte* address = guest)
        {
            if (CaptureDirectLinearTextureUpload(utility, plan, (nuint)address, offset, default, out var failure) !=
                MappedTextureSnapshotStatus.Captured)
            {
                throw new InvalidOperationException($"Direct linear texture upload could not read owned pixels. {failure}");
            }
        }

        var footprint = new HostTextureTransferFootprint(0, format, width, height, rowPitch, 0);

        VerifyHostTextureRoundTrip(queue, description, [footprint], activePixels, utility, false);
        Console.WriteLine("[graphics-probe] Direct linear texture upload GPU readback and pitch checks passed.");
    }
}
