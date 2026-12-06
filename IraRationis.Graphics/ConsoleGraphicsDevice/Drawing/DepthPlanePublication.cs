// SPDX-License-Identifier: GPL-3.0-or-later

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    // Protected by the existing TextureSubresourceWriterGate. The depth-only
    // producer cannot authorize a stencil read. Entries retire with the resource.
    private static readonly Dictionary<(nint Resource, long Generation), nint> CompletedDepthPlanes = new();
    private static readonly Dictionary<(nint Resource, long Generation), nint> CompletedStencilPlanes = new();

    private static void ValidateDepthPlaneDestination(nint target, nint queue)
    {
        var resource = (ResourceObject*)target;

        lock (TextureSubresourceWriterGate)
        {
            var whole = Volatile.Read(ref resource->HostWriterQueue);
            var key = (target, resource->Generation);
            var depth = CompletedDepthPlanes.GetValueOrDefault(key);
            var stencil = CompletedStencilPlanes.GetValueOrDefault(key);

            if (queue == 0 || (whole != 0 && whole != queue) || (depth != 0 && depth != queue) ||
                (stencil != 0 && stencil != queue))
            {
                Environment.FailFast("[graphics] Maximum-depth destination has a foreign queue writer.");
            }
        }
    }

    private static void PublishCompletedDepthPlane(nint target, nint queue)
    {
        PublishDepthStencilPlanes(target, queue, 1, true);
    }

    private static void PublishDepthStencilPlanes(nint target, nint queue, uint planes, bool completeCoverage)
    {
        if (queue == 0 || planes is 0 or > 3 || !IsResource(target))
        {
            Environment.FailFast("[graphics] Invalid depth/stencil plane publication.");
        }

        var resource = (ResourceObject*)target;

        lock (TextureSubresourceWriterGate)
        {
            var key = (target, resource->Generation);
            var whole = Volatile.Read(ref resource->HostWriterQueue);

            // Split previous whole-resource ownership into individual planes before replacing one.
            if (whole != 0)
            {
                CompletedDepthPlanes.TryAdd(key, whole);
                CompletedStencilPlanes.TryAdd(key, whole);
                Volatile.Write(ref resource->HostWriterQueue, 0);
            }

            if ((planes & 1) != 0)
            {
                UpdatePlane(CompletedDepthPlanes, key, queue, completeCoverage);
            }

            if ((planes & 2) != 0)
            {
                UpdatePlane(CompletedStencilPlanes, key, queue, completeCoverage);
            }

            if (CompletedDepthPlanes.GetValueOrDefault(key) == queue &&
                CompletedStencilPlanes.GetValueOrDefault(key) == queue)
            {
                PublishWholeResourceWriter(resource, queue, "depth-stencil-planes");
            }
        }
    }

    private static void UpdatePlane(Dictionary<(nint Resource, long Generation), nint> writers,
        (nint Resource, long Generation) key, nint queue, bool completeCoverage)
    {
        var previous = writers.GetValueOrDefault(key);
        var writer = ResolvePlaneWriter(previous, queue, completeCoverage);

        if (writer == 0)
        {
            _ = writers.Remove(key);
        }
        else
        {
            writers[key] = writer;
        }
    }

    private static nint ResolvePlaneWriter(nint previous, nint queue, bool completeCoverage)
    {
        return completeCoverage || previous == queue ? queue : 0;
    }

    private static bool ClearRectanglesCoverTexture(uint count, RECT* rects, ulong width, uint height)
    {
        if (width == 0 || height == 0 || width > int.MaxValue || height > int.MaxValue ||
            count > TextureClearCoverage.MaximumRectangles)
        {
            return false;
        }

        if (count == 0)
        {
            return true;
        }

        if (rects == null)
        {
            return false;
        }

        return TextureClearCoverage.Covers(new ReadOnlySpan<RECT>(rects, (int)count), (int)width, (int)height);
    }

    private static void VerifyClearCoverage()
    {
        TextureClearCoverageContracts.Verify();
        var rect = new RECT { left = 0, top = 0, right = 16, bottom = 16 };

        if (!ClearRectanglesCoverTexture(0, null, 16, 16) ||
            !ClearRectanglesCoverTexture(1, &rect, 16, 16) || ClearRectanglesCoverTexture(1, &rect, 32, 16) ||
            ClearRectanglesCoverTexture(1, null, 16, 16) ||
            ClearRectanglesCoverTexture(TextureClearCoverage.MaximumRectangles + 1, &rect, 16, 16))
        {
            throw new InvalidOperationException("Clear coverage publication contract failed.");
        }

        if (ResolvePlaneWriter(0, 1, false) != 0 || ResolvePlaneWriter(1, 1, false) != 1 ||
            ResolvePlaneWriter(2, 1, false) != 0 || ResolvePlaneWriter(0, 1, true) != 1)
        {
            throw new InvalidOperationException("Depth/stencil plane writer regression failed.");
        }

        var planeStorage = new ResourceDescription
        {
            Dimension = 3, Format = HostTextureViewFormats.DepthStencilTypeless, MipLevels = 1,
            DepthOrArraySize = 1, SampleCount = 1, Flags = 2
        };

        if (!IsDecorationDepthStencilPlane(planeStorage, 0) ||
            !IsDecorationDepthStencilPlane(planeStorage, 1) || IsDecorationDepthStencilPlane(planeStorage, 2))
        {
            throw new InvalidOperationException("Decoration depth/stencil plane classification failed.");
        }

        planeStorage.MipLevels = 2;
        if (IsDecorationDepthStencilPlane(planeStorage, 1))
        {
            throw new InvalidOperationException("Decoration plane classification accepted a multi-mip resource.");
        }

        planeStorage.MipLevels = 1;
        planeStorage.Flags = 4;
        if (IsDecorationDepthStencilPlane(planeStorage, 1))
        {
            throw new InvalidOperationException("Decoration plane classification accepted non-depth storage.");
        }

        Console.WriteLine(
            "[graphics-probe] Clear coverage and depth/stencil plane publication contracts passed (CPU only).");
    }
}
