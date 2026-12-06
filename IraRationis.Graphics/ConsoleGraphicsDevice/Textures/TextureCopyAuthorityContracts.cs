// /*
//  * @file TextureCopyAuthorityContracts.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\TextureCopyAuthorityContracts.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private static void VerifyTextureCopyAuthorityContracts()
    {
        var source = new ResourceDescription
        {
            Dimension = 3, Width = 8, Height = 4, MipLevels = 4, DepthOrArraySize = 3,
            Format = HostTextureViewFormats.Rgba8Unorm, SampleCount = 1
        };

        var destination = source;
        destination.Flags = 1;

        if (!IsCpuOriginTextureCopyShape(
                source: source,
                destination: destination)
            || IsCpuOriginTextureCopyShape(
                source: destination,
                destination: source))
        {
            throw new InvalidOperationException(message: "CPU-origin copy shape admission failed.");
        }

        var changed = destination;
        changed.DepthOrArraySize = 2;

        if (IsCpuOriginTextureCopyShape(
                source: source,
                destination: changed))
        {
            throw new InvalidOperationException(message: "CPU-origin copy accepted unequal array extents.");
        }

        changed = destination;
        changed.Flags = 2;

        if (IsCpuOriginTextureCopyShape(
                source: source,
                destination: changed))
        {
            throw new InvalidOperationException(message: "CPU-origin copy accepted depth destination.");
        }

        changed = destination;
        changed.SampleCount = 2;

        if (IsCpuOriginTextureCopyShape(
                source: source,
                destination: changed))
        {
            throw new InvalidOperationException(message: "CPU-origin copy accepted multisample destination.");
        }

        if (!CanCopyColorMips(
                source: destination,
                sourceMip: 1,
                destination: destination,
                destinationMip: 9)
            || CanCopyColorMips(
                source: destination,
                sourceMip: 1,
                destination: destination,
                destinationMip: 8)
            || CanCopyColorMips(
                source: destination,
                sourceMip: 1,
                destination: destination,
                destinationMip: 12)
            || !Texture2DGeometry.TryGetExtent(
                description: destination,
                subresource: 9,
                width: out var width,
                height: out var height)
            || width != 4
            || height != 2)
        {
            throw new InvalidOperationException(message: "Array subresource geometry contract failed.");
        }

        Console.WriteLine(
            value: "[graphics-probe] Explicit texture-copy authority and array geometry contracts passed (CPU only).");
    }
}
