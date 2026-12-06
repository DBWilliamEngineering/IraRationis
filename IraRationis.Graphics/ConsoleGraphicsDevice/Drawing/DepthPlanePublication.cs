// /*
//  * @file DepthPlanePublication.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\DepthPlanePublication.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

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

    private static void ValidateDepthPlaneDestination(
        nint target,
        nint queue)
    {
        var resource = (ResourceObject*)target;

        lock (TextureSubresourceWriterGate)
        {
            var whole = Volatile.Read(location: ref resource->HostWriterQueue);
            var key = (target, resource->Generation);
            var depth = CompletedDepthPlanes.GetValueOrDefault(key: key);
            var stencil = CompletedStencilPlanes.GetValueOrDefault(key: key);

            if (queue == 0
                || (whole != 0 && whole != queue)
                || (depth != 0 && depth != queue)
                || (stencil != 0 && stencil != queue))
            {
                Environment.FailFast(message: "[graphics] Maximum-depth destination has a foreign queue writer.");
            }
        }
    }

    private static void PublishCompletedDepthPlane(
        nint target,
        nint queue)
    {
        PublishDepthStencilPlanes(
            target: target,
            queue: queue,
            planes: 1,
            completeCoverage: true);
    }

    private static void PublishDepthStencilPlanes(
        nint target,
        nint queue,
        uint planes,
        bool completeCoverage)
    {
        if (queue == 0 || planes is 0 or > 3 || !IsResource(value: target))
        {
            Environment.FailFast(message: "[graphics] Invalid depth/stencil plane publication.");
        }

        var resource = (ResourceObject*)target;

        lock (TextureSubresourceWriterGate)
        {
            var key = (target, resource->Generation);
            var whole = Volatile.Read(location: ref resource->HostWriterQueue);

            // Split previous whole-resource ownership into individual planes before replacing one.
            if (whole != 0)
            {
                CompletedDepthPlanes.TryAdd(
                    key: key,
                    value: whole);

                CompletedStencilPlanes.TryAdd(
                    key: key,
                    value: whole);

                Volatile.Write(
                    location: ref resource->HostWriterQueue,
                    value: 0);
            }

            if ((planes & 1) != 0)
            {
                UpdatePlane(
                    writers: CompletedDepthPlanes,
                    key: key,
                    queue: queue,
                    completeCoverage: completeCoverage);
            }

            if ((planes & 2) != 0)
            {
                UpdatePlane(
                    writers: CompletedStencilPlanes,
                    key: key,
                    queue: queue,
                    completeCoverage: completeCoverage);
            }

            if (CompletedDepthPlanes.GetValueOrDefault(key: key) == queue
                && CompletedStencilPlanes.GetValueOrDefault(key: key) == queue)
            {
                PublishWholeResourceWriter(
                    backing: resource,
                    queue: queue,
                    operation: "depth-stencil-planes");
            }
        }
    }

    private static void UpdatePlane(
        Dictionary<(nint Resource, long Generation), nint> writers,
        (nint Resource, long Generation) key,
        nint queue,
        bool completeCoverage)
    {
        var previous = writers.GetValueOrDefault(key: key);

        var writer = ResolvePlaneWriter(
            previous: previous,
            queue: queue,
            completeCoverage: completeCoverage);

        if (writer == 0)
        {
            _ = writers.Remove(key: key);
        }
        else
        {
            writers[key: key] = writer;
        }
    }

    private static nint ResolvePlaneWriter(
        nint previous,
        nint queue,
        bool completeCoverage)
    {
        return completeCoverage || previous == queue
            ? queue
            : 0;
    }

    private static bool ClearRectanglesCoverTexture(
        uint count,
        RECT* rects,
        ulong width,
        uint height)
    {
        if (width == 0
            || height == 0
            || width > int.MaxValue
            || height > int.MaxValue
            || count > TextureClearCoverage.MaximumRectangles)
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

        return TextureClearCoverage.Covers(
            rectangles: new ReadOnlySpan<RECT>(
                pointer: rects,
                length: (int)count),
            width: (int)width,
            height: (int)height);
    }

    private static void VerifyClearCoverage()
    {
        TextureClearCoverageContracts.Verify();
        var rect = new RECT { left = 0, top = 0, right = 16, bottom = 16 };

        if (!ClearRectanglesCoverTexture(
                count: 0,
                rects: null,
                width: 16,
                height: 16)
            || !ClearRectanglesCoverTexture(
                count: 1,
                rects: &rect,
                width: 16,
                height: 16)
            || ClearRectanglesCoverTexture(
                count: 1,
                rects: &rect,
                width: 32,
                height: 16)
            || ClearRectanglesCoverTexture(
                count: 1,
                rects: null,
                width: 16,
                height: 16)
            || ClearRectanglesCoverTexture(
                count: TextureClearCoverage.MaximumRectangles + 1,
                rects: &rect,
                width: 16,
                height: 16))
        {
            throw new InvalidOperationException(message: "Clear coverage publication contract failed.");
        }

        if (ResolvePlaneWriter(
                previous: 0,
                queue: 1,
                completeCoverage: false)
            != 0
            || ResolvePlaneWriter(
                previous: 1,
                queue: 1,
                completeCoverage: false)
            != 1
            || ResolvePlaneWriter(
                previous: 2,
                queue: 1,
                completeCoverage: false)
            != 0
            || ResolvePlaneWriter(
                previous: 0,
                queue: 1,
                completeCoverage: true)
            != 1)
        {
            throw new InvalidOperationException(message: "Depth/stencil plane writer regression failed.");
        }

        var planeStorage = new ResourceDescription
        {
            Dimension = 3, Format = HostTextureViewFormats.DepthStencilTypeless, MipLevels = 1,
            DepthOrArraySize = 1, SampleCount = 1, Flags = 2
        };

        if (!IsDecorationDepthStencilPlane(
                description: planeStorage,
                subresource: 0)
            || !IsDecorationDepthStencilPlane(
                description: planeStorage,
                subresource: 1)
            || IsDecorationDepthStencilPlane(
                description: planeStorage,
                subresource: 2))
        {
            throw new InvalidOperationException(message: "Decoration depth/stencil plane classification failed.");
        }

        planeStorage.MipLevels = 2;

        if (IsDecorationDepthStencilPlane(
                description: planeStorage,
                subresource: 1))
        {
            throw new InvalidOperationException(
                message: "Decoration plane classification accepted a multi-mip resource.");
        }

        planeStorage.MipLevels = 1;
        planeStorage.Flags = 4;

        if (IsDecorationDepthStencilPlane(
                description: planeStorage,
                subresource: 1))
        {
            throw new InvalidOperationException(message: "Decoration plane classification accepted non-depth storage.");
        }

        Console.WriteLine(
            value: "[graphics-probe] Clear coverage and depth/stencil plane publication contracts passed (CPU only).");
    }
}
