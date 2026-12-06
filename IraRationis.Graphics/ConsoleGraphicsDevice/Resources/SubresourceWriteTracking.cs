// /*
//  * @file SubresourceWriteTracking.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Resources\SubresourceWriteTracking.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file SubresourceWriteTracking.cs
 * @description Tracks texture writers at the granularity selected by each color attachment.
 * @author Damon William
 * @date 2026-11-29
 */

using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static readonly Lock TextureSubresourceWriterGate = new();

    private static readonly Dictionary<(nint Resource, long Generation), TextureSubresourceWriters>
        ColorSubresourceWriters = new();

    private static bool SupportsColorSubresourceTracking(
        in ResourceDescription resource)
    {
        const uint texture2D = (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_TEXTURE2D;

        const uint color = (uint)(D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET
            | D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS);

        const uint depthStencil = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL;

        return resource.Dimension == texture2D
            && (resource.MipLevels > 1 || resource.DepthOrArraySize > 1)
            && ((resource.Flags & color) != 0 || BlockCopyPolicy.IsCompressed(format: resource.Format))
            && (resource.Flags & depthStencil) == 0;
    }

    private static void MarkSubmittedColorSubresources(
        nint queue,
        in AttachmentWrite write)
    {
        if (queue == 0 || !IsResource(value: write.Resource))
        {
            return;
        }

        var resource = (ResourceObject*)write.Resource;
        var key = (write.Resource, resource->Generation);

        lock (TextureSubresourceWriterGate)
        {
            if (!ColorSubresourceWriters.TryGetValue(
                    key: key,
                    value: out var writers))
            {
                writers = new TextureSubresourceWriters(
                    previousWholeWriter: Volatile.Read(location: ref resource->HostWriterQueue));

                ColorSubresourceWriters.Add(
                    key: key,
                    value: writers);
            }

            // Whole-resource consumers cannot infer whose data is visible from one selected mip.
            Volatile.Write(
                location: ref resource->HostWriterQueue,
                value: 0);

            for (var offset = 0U; offset < write.SubresourceCount; offset++)
            {
                writers.Queues[key: write.FirstSubresource + offset * write.SubresourceStride] = queue;
            }
        }
    }

    private static void PublishCompleteColorMip(
        nint queue,
        nint resource,
        uint mip)
    {
        var backing = (ResourceObject*)resource;
        var key = (resource, backing->Generation);

        lock (TextureSubresourceWriterGate)
        {
            // Only an explicitly complete write supersedes incomplete rectangular content.
            _ = PendingRegionImages.Remove(key: key);

            if (SupportsColorSubresourceTracking(resource: backing->Description))
            {
                MarkSubmittedColorSubresources(
                    queue: queue,
                    write: new AttachmentWrite(
                        SegmentIndex: 0,
                        Resource: resource,
                        FirstSubresource: mip,
                        SubresourceCount: 1));
            }
            else
            {
                MarkGpuWrite(
                    resource: resource,
                    queue: queue);
            }

            if (!DecorationDiagnosticWriters.TryGetValue(
                    key: key,
                    value: out var diagnostics))
            {
                return;
            }

            _ = diagnostics.Remove(key: mip);

            if (diagnostics.Count == 0)
            {
                _ = DecorationDiagnosticWriters.Remove(key: key);
            }
        }
    }

    private static nint GetColorSubresourceWriter(
        nint value,
        uint subresource)
    {
        if (!IsResource(value: value))
        {
            return 0;
        }

        var resource = (ResourceObject*)value;

        lock (TextureSubresourceWriterGate)
        {
            return ColorSubresourceWriters.TryGetValue(
                key: (value, resource->Generation),
                value: out var writers)
                ? writers.Queues.GetValueOrDefault(
                    key: subresource,
                    defaultValue: writers.PreviousWholeWriter)
                : Volatile.Read(location: ref resource->HostWriterQueue);
        }
    }

    private static void ForgetTextureSubresourceWriters(
        nint value,
        ResourceObject* resource)
    {
        lock (TextureSubresourceWriterGate)
        {
            _ = PendingRegionImages.Remove(key: (value, resource->Generation));
            _ = DecorationDiagnosticWriters.Remove(key: (value, resource->Generation));
            _ = CompletedDepthPlanes.Remove(key: (value, resource->Generation));
            _ = CompletedStencilPlanes.Remove(key: (value, resource->Generation));
        }

        if (!SupportsColorSubresourceTracking(resource: resource->Description))
        {
            return;
        }

        lock (TextureSubresourceWriterGate)
        {
            _ = ColorSubresourceWriters.Remove(key: (value, resource->Generation));
        }
    }
}
