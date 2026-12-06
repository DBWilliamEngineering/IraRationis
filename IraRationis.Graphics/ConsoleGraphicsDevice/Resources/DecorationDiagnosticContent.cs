// /*
//  * @file DecorationDiagnosticContent.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Resources\DecorationDiagnosticContent.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int MaximumDiagnosticDecorationResources = 8192;

    // Only explicit opt-in consumers can read these approximate results. Entries are
    // generation/host/subresource scoped and never promoted to the normal writer ledger.
    private static readonly bool AllowDecorationDiagnostics =
        Environment.GetEnvironmentVariable(variable: "IRX_DECORATION_DIAGNOSTICS") == "1";
    private static readonly Dictionary<(nint Resource, long Generation),
        Dictionary<uint, (nint Host, nint Queue)>> DecorationDiagnosticWriters = new();

    private static void MarkCompletedDiagnosticMesh(
        nint queue,
        MeshStencilPreparation mesh)
    {
        if (!IsResource(value: mesh.TargetResource)
            || ((ResourceObject*)mesh.TargetResource)->Generation != mesh.TargetGeneration
            || ((ResourceObject*)mesh.TargetResource)->HostResource != mesh.TargetHost)
        {
            Environment.FailFast(message: "[graphics] R22 mesh diagnostic target changed at completion.");
        }

        var subresource = mesh.ColorTargets is { Length: > 0 } targets
            ? targets[0].Subresource
            : 1U;

        MarkDecorationDiagnosticWrite(
            queue: queue,
            resource: mesh.TargetResource,
            subresource: subresource);
    }

    private static void MarkDecorationDiagnosticWrite(
        nint queue,
        nint resource,
        uint subresource)
    {
        if (queue == 0 || !IsResource(value: resource))
        {
            Environment.FailFast(message: "[graphics] R22 diagnostic producer requires a live resource and queue.");
        }

        var backing = (ResourceObject*)resource;
        var key = (resource, backing->Generation);

        lock (TextureSubresourceWriterGate)
        {
            if (PendingRegionImages.ContainsKey(key: key))
            {
                Environment.FailFast(
                    message: "[graphics] incomplete region image cannot be published as a diagnostic whole mip.");
            }

            if (!DecorationDiagnosticWriters.TryGetValue(
                    key: key,
                    value: out var diagnostic))
            {
                if (DecorationDiagnosticWriters.Count >= MaximumDiagnosticDecorationResources)
                {
                    Environment.FailFast(message: "[graphics] R22 diagnostic producer capacity exhausted.");
                }

                diagnostic = new Dictionary<uint, (nint Host, nint Queue)>();

                DecorationDiagnosticWriters.Add(
                    key: key,
                    value: diagnostic);
            }

            diagnostic[key: subresource] = (backing->HostResource, queue);

            if (SupportsColorSubresourceTracking(resource: backing->Description))
            {
                if (!ColorSubresourceWriters.TryGetValue(
                        key: key,
                        value: out var writers))
                {
                    writers = new TextureSubresourceWriters(
                        previousWholeWriter: Volatile.Read(location: ref backing->HostWriterQueue));

                    ColorSubresourceWriters.Add(
                        key: key,
                        value: writers);
                }

                writers.Queues[key: subresource] = 0;
            }

            // A partial or diagnostic write does not establish authoritative content.
            Volatile.Write(
                location: ref backing->HostWriterQueue,
                value: 0);
        }

        TraceGraphicsSuccess(
            message: $"[graphics] R22 diagnostic producer completed: resource=0x{resource:X}; "
            + $"generation={backing->Generation}; subresource={subresource}; queue=0x{queue:X}.");
    }

    private static bool HasConflictingDiagnosticWriter(
        nint resource,
        uint subresource,
        nint queue)
    {
        if (!IsResource(value: resource))
        {
            return true;
        }

        var backing = (ResourceObject*)resource;

        lock (TextureSubresourceWriterGate)
        {
            return DecorationDiagnosticWriters.TryGetValue(
                    key: (resource, backing->Generation),
                    value: out var entries)
                && entries.TryGetValue(
                    key: subresource,
                    value: out var entry)
                && (entry.Queue != queue || entry.Host != backing->HostResource);
        }
    }

    private static bool TryReadDecorationProducer(
        nint resource,
        uint subresource,
        nint queue,
        out bool diagnostic)
    {
        return CheckDecorationContent(
            resource: resource,
            subresource: subresource,
            queue: queue,
            requireProducer: true,
            diagnostic: out diagnostic);
    }

    private static bool CheckDecorationDestination(
        nint resource,
        uint subresource,
        nint queue,
        out bool diagnostic)
    {
        return CheckDecorationContent(
            resource: resource,
            subresource: subresource,
            queue: queue,
            requireProducer: false,
            diagnostic: out diagnostic);
    }

    private static bool CheckDecorationContent(
        nint resource,
        uint subresource,
        nint queue,
        bool requireProducer,
        out bool diagnostic)
    {
        diagnostic = false;

        if (queue == 0 || !IsResource(value: resource))
        {
            return false;
        }

        var backing = (ResourceObject*)resource;

        lock (TextureSubresourceWriterGate)
        {
            var key = (resource, backing->Generation);

            if (PendingRegionImages.ContainsKey(key: key))
            {
                return false;
            }

            var wholeWriter = Volatile.Read(location: ref backing->HostWriterQueue);

            var writer = ColorSubresourceWriters.TryGetValue(
                key: key,
                value: out var writers)
                ? writers.Queues.GetValueOrDefault(
                    key: subresource,
                    defaultValue: writers.PreviousWholeWriter)
                : wholeWriter;

            // For the single-mip, single-slice depth/stencil contract, subresource 1
            // is the stencil plane, not a color mip. A depth-only write must not
            // authorize it. Preserve explicit plane ownership across consumers.
            if (IsDecorationDepthStencilPlane(
                    description: backing->Description,
                    subresource: subresource)
                && wholeWriter == 0)
            {
                var planeWriters = subresource == 0
                    ? CompletedDepthPlanes
                    : CompletedStencilPlanes;

                writer = planeWriters.GetValueOrDefault(key: key);
            }

            if (writer != 0 && writer != queue)
            {
                return false;
            }

            if (DecorationDiagnosticWriters.TryGetValue(
                    key: key,
                    value: out var entries)
                && entries.TryGetValue(
                    key: subresource,
                    value: out var entry))
            {
                diagnostic = true;

                return AllowDecorationDiagnostics
                    && entry.Queue == queue
                    && entry.Host != 0
                    && backing->HostResource == entry.Host;
            }

            return !requireProducer || (writer == queue && backing->HostResource != 0);
        }
    }

    private static bool IsDecorationDepthStencilPlane(
        in ResourceDescription description,
        uint subresource)
    {
        return subresource <= 1
            && description.Dimension == 3
            && description.Format == HostTextureViewFormats.DepthStencilTypeless
            && description.MipLevels == 1
            && description.DepthOrArraySize == 1
            && description.SampleCount == 1
            && (description.Flags & 2U) != 0;
    }
}
