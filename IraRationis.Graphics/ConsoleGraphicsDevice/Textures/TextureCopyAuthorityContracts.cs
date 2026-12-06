// SPDX-License-Identifier: GPL-3.0-or-later

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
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

        if (!IsCpuOriginTextureCopyShape(source, destination) || IsCpuOriginTextureCopyShape(destination, source))
        {
            throw new InvalidOperationException("CPU-origin copy shape admission failed.");
        }

        var changed = destination;
        changed.DepthOrArraySize = 2;
        if (IsCpuOriginTextureCopyShape(source, changed))
        {
            throw new InvalidOperationException("CPU-origin copy accepted unequal array extents.");
        }

        changed = destination;
        changed.Flags = 2;
        if (IsCpuOriginTextureCopyShape(source, changed))
        {
            throw new InvalidOperationException("CPU-origin copy accepted depth destination.");
        }

        changed = destination;
        changed.SampleCount = 2;
        if (IsCpuOriginTextureCopyShape(source, changed))
        {
            throw new InvalidOperationException("CPU-origin copy accepted multisample destination.");
        }

        if (!CanCopyColorMips(destination, 1, destination, 9) ||
            CanCopyColorMips(destination, 1, destination, 8) ||
            CanCopyColorMips(destination, 1, destination, 12) ||
            !Texture2DGeometry.TryGetExtent(destination, 9, out var width, out var height) || width != 4 || height != 2)
        {
            throw new InvalidOperationException("Array subresource geometry contract failed.");
        }

        Console.WriteLine("[graphics-probe] Explicit texture-copy authority and array geometry contracts passed (CPU only).");
    }
}
