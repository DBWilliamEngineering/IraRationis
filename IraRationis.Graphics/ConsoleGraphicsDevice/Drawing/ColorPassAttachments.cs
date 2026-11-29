/*
 * @file ColorPassAttachments.cs
 * @description Binds ordered RTV slots, transitions their subresources, and publishes the written slots.
 * @author Damon William
 * @date 2026-11-29
 */

using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const uint ColorPassCommonState = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON;
    private const uint ColorPassTargetState = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET;
    private const uint ColorPassDescriptorKind = 20;

    private static bool TryResolveColorPassAttachments(nint list, ReadOnlySpan<ulong> handles,
        ReadOnlySpan<DXGI_FORMAT> formats, ulong width, uint height, nint excludedSource, nint excludedDepth,
        Span<ColorPassAttachment> attachments, bool allowMipViews)
    {
        if (handles.Length != formats.Length || handles.Length != attachments.Length ||
            handles.Length is 0 or > D3D12.D3D12_SIMULTANEOUS_RENDER_TARGET_COUNT)
        {
            return false;
        }

        for (var slot = 0; slot < handles.Length; slot++)
        {
            if (!TryResolveClear(list, handles[slot], ColorPassDescriptorKind, out var host, out var descriptor,
                    out var format, out var resource, out var view, allowMipViews, reportFailure: true) ||
                format != (uint)formats[slot] || host == excludedSource || host == excludedDepth ||
                !TryGetColorPassSubresource(((ResourceObject*)resource)->Description, view, width, height,
                    out var subresource))
            {
                return false;
            }

            for (var previous = 0; previous < slot; previous++)
            {
                if (attachments[previous].Host == host)
                {
                    return false;
                }
            }

            attachments[slot] = new ColorPassAttachment(resource, host, descriptor, subresource,
                view.CoversAllSubresources(((ResourceObject*)resource)->Description));
        }

        return true;
    }

    private static bool TryGetColorPassSubresource(in ResourceDescription texture,
        in RenderTargetClearView view, ulong width, uint height, out uint subresource)
    {
        const uint texture2D = (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_TEXTURE2D;
        const int maximumExtent = 16_384;
        subresource = 0;

        if (texture.Dimension != texture2D || texture.SampleCount != 1 || texture.SampleQuality != 0 ||
            texture.Width is 0 or > maximumExtent || texture.Height is 0 or > maximumExtent ||
            texture.MipLevels is 0 or > 15 || view.Mip >= texture.MipLevels ||
            view.SliceCount != 1 || view.FirstSlice >= texture.DepthOrArraySize ||
            Math.Max(1UL, texture.Width >> (int)view.Mip) != width ||
            Math.Max(1U, texture.Height >> (int)view.Mip) != height)
        {
            return false;
        }

        subresource = view.Mip + view.FirstSlice * texture.MipLevels;

        return true;
    }

    private static void BindColorPassAttachments(nint list, ReadOnlySpan<ColorPassAttachment> attachments,
        D3D12_CPU_DESCRIPTOR_HANDLE* depth)
    {
        var descriptors = stackalloc D3D12_CPU_DESCRIPTOR_HANDLE[attachments.Length];

        for (var slot = 0; slot < attachments.Length; slot++)
        {
            var attachment = attachments[slot];

            TransitionHostResource(list, attachment.Host, ColorPassCommonState, ColorPassTargetState,
                subresource: attachment.Subresource);
            descriptors[slot] = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = attachment.Descriptor };
        }

        ((ID3D12GraphicsCommandList*)list)->OMSetRenderTargets((uint)attachments.Length, descriptors, false, depth);
    }

    private static void FinishColorPassAttachments(nint list, RecordedCommandState state,
        ReadOnlySpan<ColorPassAttachment> attachments, uint writableSlots)
    {
        ((ID3D12GraphicsCommandList*)list)->OMSetRenderTargets(0, null, false, null);

        for (var slot = 0; slot < attachments.Length; slot++)
        {
            var attachment = attachments[slot];

            TransitionHostResource(list, attachment.Host, ColorPassTargetState, ColorPassCommonState,
                subresource: attachment.Subresource);

            if ((writableSlots & (1U << slot)) == 0)
            {
                continue;
            }

            if (attachment.CoversResource)
            {
                state.RecordAttachmentWrite(attachment.Resource);
            }
            else
            {
                state.RecordAttachmentSubresourceWrite(attachment.Resource, attachment.Subresource, 1, 1);
            }
        }
    }
}
