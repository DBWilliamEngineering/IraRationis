// /*
//  * @file ColorPassAttachments.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\ColorPassAttachments.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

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

    private static bool TryResolveColorPassAttachments(
        nint list,
        ReadOnlySpan<ulong> handles,
        ReadOnlySpan<DXGI_FORMAT> formats,
        ulong width,
        uint height,
        nint excludedSource,
        nint excludedDepth,
        Span<ColorPassAttachment> attachments,
        bool allowMipViews,
        uint? writableSlots = null)
    {
        if (handles.Length != formats.Length
            || handles.Length != attachments.Length
            || handles.Length is 0 or > D3D12.D3D12_SIMULTANEOUS_RENDER_TARGET_COUNT)
        {
            return false;
        }

        var availableSlots = (1U << handles.Length) - 1;
        var activeSlots = writableSlots ?? availableSlots;

        if (activeSlots == 0 || (activeSlots & ~availableSlots) != 0)
        {
            return false;
        }

        for (var slot = 0; slot < handles.Length; slot++)
        {
            if ((activeSlots & (1U << slot)) == 0)
            {
                if (!TryResolveNullColorPassAttachment(
                        list: list,
                        format: formats[index: slot],
                        attachment: out attachments[index: slot]))
                {
                    return false;
                }

                continue;
            }

            if (!TryResolveClear(
                    self: list,
                    handle: handles[index: slot],
                    kind: ColorPassDescriptorKind,
                    host: out var host,
                    cpuHandle: out var descriptor,
                    viewFormat: out var format,
                    guestResource: out var resource,
                    colorView: out var view,
                    allowExpandedColorView: allowMipViews,
                    reportFailure: true)
                || format != (uint)formats[index: slot]
                || host == excludedSource
                || host == excludedDepth
                || !TryGetColorPassSubresource(
                    texture: ((ResourceObject*)resource)->Description,
                    view: view,
                    width: width,
                    height: height,
                    subresource: out var subresource))
            {
                return false;
            }

            for (var previous = 0; previous < slot; previous++)
            {
                if (attachments[index: previous].Host == host)
                {
                    return false;
                }
            }

            var backing = (ResourceObject*)resource;

            attachments[index: slot] = new ColorPassAttachment(
                Resource: resource,
                Host: host,
                Descriptor: descriptor,
                Subresource: subresource,
                CoversResource: view.CoversAllSubresources(texture: backing->Description),
                ResourceGeneration: backing->Generation);
        }

        return true;
    }

    private static bool TryResolveNullColorPassAttachment(
        nint list,
        DXGI_FORMAT format,
        out ColorPassAttachment attachment)
    {
        attachment = default(ColorPassAttachment);

        if (_host == null || Host(value: list) == 0 || format == DXGI_FORMAT.DXGI_FORMAT_UNKNOWN)
        {
            return false;
        }

        var state = StateFor(self: list);

        if (state.NullColorTargetViews is { } views
            && views.TryGetValue(
                key: format,
                value: out var cached))
        {
            attachment = new ColorPassAttachment(
                Resource: 0,
                Host: 0,
                Descriptor: cached,
                Subresource: 0,
                CoversResource: false);

            return true;
        }

        if (state.HostViews.Count >= MaximumCommandHostViews
            || !SupportsHostTextureAccess(
                format: (uint)format,
                requiredSupport: D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_RENDER_TARGET))
        {
            return false;
        }

        var heapDescription = new D3D12_DESCRIPTOR_HEAP_DESC
        {
            Type = D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV,
            NumDescriptors = 1
        };

        var iid = DescriptorHeapId;
        void* heap = null;

        try
        {
            if ((int)_host->CreateDescriptorHeap(
                    pDescriptorHeapDesc: &heapDescription,
                    riid: &iid,
                    ppvHeap: &heap)
                < 0
                || heap == null)
            {
                return false;
            }

            var descriptor = ((ID3D12DescriptorHeap*)heap)->GetCPUDescriptorHandleForHeapStart();

            if (descriptor.ptr == 0)
            {
                return false;
            }

            var view = RenderTargetClearView.SingleTexture.CreateHostView(format: (uint)format);

            _host->CreateRenderTargetView(
                pResource: null,
                pDesc: &view,
                DestDescriptor: descriptor);

            state.HostViews.Add(item: (nint)heap);
            heap = null;

            (state.NullColorTargetViews ??= new Dictionary<DXGI_FORMAT, nuint>()).Add(
                key: format,
                value: descriptor.ptr);

            attachment = new ColorPassAttachment(
                Resource: 0,
                Host: 0,
                Descriptor: descriptor.ptr,
                Subresource: 0,
                CoversResource: false);

            return true;
        }
        finally
        {
            ReleaseHostObject(value: (nint)heap);
        }
    }

    private static bool TryGetColorPassSubresource(
        in ResourceDescription texture,
        in RenderTargetClearView view,
        ulong width,
        uint height,
        out uint subresource)
    {
        const uint texture2D = (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_TEXTURE2D;
        const int maximumExtent = 16_384;
        subresource = 0;

        if (texture.Dimension != texture2D
            || texture.SampleCount != 1
            || texture.SampleQuality != 0
            || texture.Width is 0 or > maximumExtent
            || texture.Height is 0 or > maximumExtent
            || texture.MipLevels is 0 or > 15
            || view.Mip >= texture.MipLevels
            || view.SliceCount != 1
            || view.FirstSlice >= texture.DepthOrArraySize
            || Math.Max(
                val1: 1UL,
                val2: texture.Width >> (int)view.Mip)
            != width
            || Math.Max(
                val1: 1U,
                val2: texture.Height >> (int)view.Mip)
            != height)
        {
            return false;
        }

        subresource = view.Mip + view.FirstSlice * texture.MipLevels;

        return true;
    }

    private static void BindColorPassAttachments(
        nint list,
        ReadOnlySpan<ColorPassAttachment> attachments,
        D3D12_CPU_DESCRIPTOR_HANDLE* depth)
    {
        var descriptors = stackalloc D3D12_CPU_DESCRIPTOR_HANDLE[attachments.Length];

        for (var slot = 0; slot < attachments.Length; slot++)
        {
            var attachment = attachments[index: slot];

            if (attachment.Host != 0)
            {
                TransitionHostResource(
                    list: list,
                    resource: attachment.Host,
                    before: ColorPassCommonState,
                    after: ColorPassTargetState,
                    subresource: attachment.Subresource);
            }

            descriptors[slot] = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = attachment.Descriptor };
        }

        ((ID3D12GraphicsCommandList*)list)->OMSetRenderTargets(
            NumRenderTargetDescriptors: (uint)attachments.Length,
            pRenderTargetDescriptors: descriptors,
            RTsSingleHandleToDescriptorRange: false,
            pDepthStencilDescriptor: depth);
    }

    private static void FinishColorPassAttachments(
        nint list,
        RecordedCommandState state,
        ReadOnlySpan<ColorPassAttachment> attachments,
        uint writableSlots)
    {
        ((ID3D12GraphicsCommandList*)list)->OMSetRenderTargets(
            NumRenderTargetDescriptors: 0,
            pRenderTargetDescriptors: null,
            RTsSingleHandleToDescriptorRange: false,
            pDepthStencilDescriptor: null);

        for (var slot = 0; slot < attachments.Length; slot++)
        {
            var attachment = attachments[index: slot];

            if (attachment.Host == 0)
            {
                continue;
            }

            TransitionHostResource(
                list: list,
                resource: attachment.Host,
                before: ColorPassTargetState,
                after: ColorPassCommonState,
                subresource: attachment.Subresource);

            if ((writableSlots & (1U << slot)) == 0)
            {
                continue;
            }

            if (attachment.CoversResource)
            {
                state.RecordAttachmentWrite(resource: attachment.Resource);
            }
            else
            {
                state.RecordAttachmentSubresourceWrite(
                    resource: attachment.Resource,
                    firstSubresource: attachment.Subresource,
                    count: 1,
                    stride: 1);
            }
        }
    }
}
