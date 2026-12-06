// /*
//  * @file SampledTextureReadiness.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Resources\SampledTextureReadiness.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    // The guest view, not the entire allocation, determines which color subresources must be ready.
    // Depth and volume views retain the existing whole-resource producer contract.
    private static SampledTextureReadiness GetSampledTextureReadiness(
        PlanarColorTextureBinding binding,
        nint queue)
    {
        var source = binding.Source;

        if (queue == 0 || !IsResource(value: source.Resource))
        {
            return SampledTextureReadiness.Invalid;
        }

        var resource = (ResourceObject*)source.Resource;

        if (resource->Generation != source.Generation
            || resource->HostResource == 0
            || resource->HostResource != binding.Host)
        {
            return SampledTextureReadiness.Invalid;
        }

        var description = resource->Description;
        uint firstMip = 0, firstSlice = 0;
        uint mips = description.MipLevels, slices = description.DepthOrArraySize;
        var color2D = description.Dimension == 3 && !binding.DepthPlaneSubresource.HasValue;

        if (color2D && source.Description is { } view)
        {
            if (view.Length != 40
                || ReadDescriptorUInt32(
                    bytes: view,
                    offset: 4) is not (4 or 5))
            {
                return SampledTextureReadiness.Invalid;
            }

            firstMip = ReadDescriptorUInt32(
                bytes: view,
                offset: 16);

            if (firstMip >= mips)
            {
                return SampledTextureReadiness.Invalid;
            }

            var count = ReadDescriptorUInt32(
                bytes: view,
                offset: 20);

            mips = count == uint.MaxValue
                ? mips - firstMip
                : count;

            if (ReadDescriptorUInt32(
                    bytes: view,
                    offset: 4)
                == 5)
            {
                firstSlice = ReadDescriptorUInt32(
                    bytes: view,
                    offset: 24);

                slices = ReadDescriptorUInt32(
                    bytes: view,
                    offset: 28);
            }
            else
            {
                slices = 1;
            }
        }

        if (color2D
            && (mips == 0
                || slices == 0
                || firstMip >= description.MipLevels
                || mips > description.MipLevels - firstMip
                || firstSlice >= description.DepthOrArraySize
                || slices > description.DepthOrArraySize - firstSlice))
        {
            return SampledTextureReadiness.Invalid;
        }

        lock (TextureSubresourceWriterGate)
        {
            var key = (source.Resource, resource->Generation);

            if (PendingRegionImages.TryGetValue(
                    key: key,
                    value: out var region))
            {
                return region.Host != binding.Host
                    ? SampledTextureReadiness.Invalid
                    : region.Queue != queue
                        ? SampledTextureReadiness.ForeignQueue
                        : SampledTextureReadiness.Partial;
            }

            var whole = Volatile.Read(location: ref resource->HostWriterQueue);

            _ = DecorationDiagnosticWriters.TryGetValue(
                key: key,
                value: out var diagnostics);

            if (!color2D)
            {
                if (diagnostics != null
                    && (binding.DepthPlaneSubresource is { } plane
                        ? diagnostics.ContainsKey(key: plane)
                        : diagnostics.Count != 0))
                {
                    return SampledTextureReadiness.Diagnostic;
                }

                if (binding.DepthPlaneSubresource is { } subresource)
                {
                    if (subresource > 1)
                    {
                        return SampledTextureReadiness.Invalid;
                    }

                    var planeWriters = subresource == 0
                        ? CompletedDepthPlanes
                        : CompletedStencilPlanes;

                    if (planeWriters.TryGetValue(
                            key: key,
                            value: out var planeWriter))
                    {
                        return planeWriter == queue
                            ? SampledTextureReadiness.Ready
                            : SampledTextureReadiness.ForeignQueue;
                    }
                }

                return whole == 0
                    ? SampledTextureReadiness.Missing
                    : whole == queue
                        ? SampledTextureReadiness.Ready
                        : SampledTextureReadiness.ForeignQueue;
            }

            _ = ColorSubresourceWriters.TryGetValue(
                key: key,
                value: out var writers);

            var missing = false;
            var ready = false;

            for (var slice = firstSlice; slice < firstSlice + slices; slice++)
            {
                for (var mip = firstMip; mip < firstMip + mips; mip++)
                {
                    var subresource = mip + slice * description.MipLevels;

                    if (diagnostics != null && diagnostics.ContainsKey(key: subresource))
                    {
                        return SampledTextureReadiness.Diagnostic;
                    }

                    var writer = writers == null
                        ? whole
                        : writers.Queues.GetValueOrDefault(
                            key: subresource,
                            defaultValue: writers.PreviousWholeWriter);

                    if (writer != 0 && writer != queue)
                    {
                        return SampledTextureReadiness.ForeignQueue;
                    }

                    missing |= writer == 0;
                    ready |= writer == queue;
                }
            }

            if (missing)
            {
                return ready
                    ? SampledTextureReadiness.Partial
                    : SampledTextureReadiness.Missing;
            }

            return SampledTextureReadiness.Ready;
        }
    }

    private enum SampledTextureReadiness : byte
    {
        Missing,

        Ready,

        ForeignQueue,

        Partial,

        Diagnostic,

        Invalid
    }
}
