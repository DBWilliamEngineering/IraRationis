// /*
//  * @file CommandOperations.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Commands\CommandOperations.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Device.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const ulong UploadBudget = 128UL << 20;

    private const ulong MaximumDeferredCopy = 1UL << 30;

    private const int MaximumRecordedTargetViews = 64;

    private const int GuestCopyTextureRegionSlot = 16;

    private const int GuestResolveSubresourceSlot = 19;

    private const int GuestClearRenderTargetSlot = 52;

    private static readonly ConcurrentDictionary<string, long> IncompleteOperations = new();

    private static readonly bool AllowIncompleteOperations =
        Environment.GetEnvironmentVariable(variable: "IRX_ALLOW_INCOMPLETE_RENDERING") == "1";

    private static void IncompleteOperation(
        nint self,
        string operation,
        string reason)
    {
        _ = StateFor(self: self);

        var count = IncompleteOperations.AddOrUpdate(
            key: operation,
            addValue: 1,
            updateValueFactory: static (_, previous) => previous + 1);

        if (count <= 4 || (count & (count - 1)) == 0)
        {
            Console.Error.WriteLine(value: $"[graphics] {operation} #{count} not executed: {reason}.");
        }

        if (!AllowIncompleteOperations)
        {
            Environment.FailFast(
                message:
                $"[graphics] {operation} requires {reason}. IRX_ALLOW_INCOMPLETE_RENDERING=1 enables diagnostic-only continuation (incorrect frames possible).");
        }
    }

    private static bool TryResolveClear(
        nint self,
        ulong handle,
        uint kind,
        out nint host,
        out nuint cpuHandle,
        out uint viewFormat,
        bool reportFailure = false)
    {
        return TryResolveClear(
            self: self,
            handle: handle,
            kind: kind,
            host: out host,
            cpuHandle: out cpuHandle,
            viewFormat: out viewFormat,
            guestResource: out var _,
            reportFailure: reportFailure);
    }

    private static bool TryResolveClear(
        nint self,
        ulong handle,
        uint kind,
        out nint host,
        out nuint cpuHandle,
        out uint viewFormat,
        out nint guestResource,
        bool reportFailure = false)
    {
        return TryResolveClear(
            self: self,
            handle: handle,
            kind: kind,
            host: out host,
            cpuHandle: out cpuHandle,
            viewFormat: out viewFormat,
            guestResource: out guestResource,
            colorView: out var _,
            allowExpandedColorView: false,
            reportFailure: reportFailure);
    }

    private static bool TryResolveClear(
        nint self,
        ulong handle,
        uint kind,
        out nint host,
        out nuint cpuHandle,
        out uint viewFormat,
        out nint guestResource,
        out RenderTargetClearView colorView,
        bool allowExpandedColorView,
        bool reportFailure)
    {
        host = 0;

        cpuHandle = 0;

        viewFormat = 0;

        guestResource = 0;
        colorView = RenderTargetClearView.SingleTexture;

        var state = StateFor(self: self);

        if (Host(value: self) == 0 || *(uint*)(self + 0x10) != 0 || handle == 0)
        {
            return RejectClearView(
                reportFailure: reportFailure,
                reason: "invalid command list or target handle");
        }

        DescriptorToken token = default;

        nuint transferred = 0;

        if (ReadProcessMemory(
                process: -1,
                address: (void*)(nuint)handle,
                buffer: &token,
                size: (nuint)sizeof(DescriptorToken),
                transferred: &transferred)
            == 0
            || transferred != (nuint)sizeof(DescriptorToken))
        {
            return RejectClearView(
                reportFailure: reportFailure,
                reason: $"unreadable descriptor token at 0x{handle:X}");
        }

        if (token.Tag != DescriptorTag || token.Kind != kind)
        {
            return RejectClearView(
                reportFailure: reportFailure,
                reason:
                $"descriptor token at 0x{handle:X} has tag=0x{token.Tag:X}, kind={token.Kind}, expectedKind={kind}");
        }

        // IDs intern the descriptor bytes and resource generation. Re-read the guest slot even on a cache hit.
        var key = (kind, token.Id);

        if (state.TargetViews is { } targetViews
            && targetViews.TryGetValue(
                key: key,
                value: out var cached))
        {
            if (cached.ClearOnly && !allowExpandedColorView)
            {
                return RejectClearView(
                    reportFailure: reportFailure,
                    reason: "target view is supported for color clears only");
            }

            if (!IsResource(value: cached.Resource)
                || ((ResourceObject*)cached.Resource)->Generation != cached.ResourceGeneration
                || ((ResourceObject*)cached.Resource)->HostResource != cached.HostResource)
            {
                return RejectClearView(
                    reportFailure: reportFailure,
                    reason: "cached target resource changed");
            }

            host = cached.HostResource;
            cpuHandle = cached.CpuHandle;
            viewFormat = cached.Format;
            guestResource = cached.Resource;
            colorView = cached.ColorView;

            return true;
        }

        if (state.HostViews.Count >= MaximumCommandHostViews)
        {
            return RejectClearView(
                reportFailure: reportFailure,
                reason: "descriptor heap budget exhausted");
        }

        DescriptorMetadata? metadata;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(
                key: token.Id,
                value: out metadata);
        }

        if (metadata == null || !IsResource(value: metadata.Resource))
        {
            return RejectClearView(
                reportFailure: reportFailure,
                reason: "descriptor resource is missing or not live");
        }

        var resource = (ResourceObject*)metadata.Resource;
        var description = resource->Description;
        var depth = kind == 21;

        if (resource->Generation != metadata.ResourceGeneration || metadata.Kind != kind)
        {
            return RejectClearView(
                reportFailure: reportFailure,
                reason: "stale or mismatched target descriptor");
        }

        var standardView = HostTextureViewFormats.TryResolveTargetView(
            guest: description,
            depth: depth,
            descriptor: metadata.Description,
            viewFormat: out viewFormat);

        var expandedView = !standardView
            && allowExpandedColorView
            && !depth
            && HostTextureViewFormats.TryResolveRenderTargetClear(
                guest: description,
                descriptor: metadata.Description,
                format: out viewFormat,
                view: out colorView)
            && SupportsHostTextureAccess(
                format: viewFormat,
                requiredSupport: D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_RENDER_TARGET);

        if (!standardView && !expandedView)
        {
            if (reportFailure)
            {
                var descriptor = metadata.Description is { Length: <= 24 } bytes
                    ? Convert.ToHexString(inArray: bytes)
                    : "none";

                Console.Error.WriteLine(
                    value: $"[graphics] target view REFUSED: guestFormat={description.Format}; "
                    + $"hostFormat={HostTextureViewFormats.BackingFormat(guest: description)}; viewFormat={viewFormat}; "
                    + $"dimension={description.Dimension}; slices={description.DepthOrArraySize}; mips={description.MipLevels}; "
                    + $"samples={description.SampleCount}; flags=0x{description.Flags:X}; descriptor={descriptor}; "
                    + $"descriptorBytes={metadata.Description?.Length ?? 0}.");
            }

            return false;
        }

        state.RetainObject(value: metadata.Resource);

        var materialized = MaterializeHostResource(
            value: metadata.Resource,
            host: out host);

        if (materialized < 0 || host == 0)
        {
            return RejectClearView(
                reportFailure: reportFailure,
                reason: $"host resource allocation HRESULT=0x{materialized:X8}");
        }

        var heapDescription = new DescriptorHeapDescription
        {
            Kind = depth
                ? 3U
                : 2U,
            Count = 1
        };

        var iid = DescriptorHeapId;
        var device = (nint)_host;

        _ = state.HostViews.EnsureCapacity(capacity: state.HostViews.Count + 1);

        nint heap = 0;

        var resultCode =
            ((delegate* unmanaged[Stdcall]<nint, DescriptorHeapDescription*, Guid*, nint*, int>)Slot(
                value: device,
                index: 14))(
                device,
                &heapDescription,
                &iid,
                &heap);

        if (resultCode < 0 || heap == 0)
        {
            if (heap != 0)
            {
                _ = HostRelease(value: heap);
            }

            return RejectClearView(
                reportFailure: reportFailure,
                reason: $"host view heap HRESULT=0x{resultCode:X8}");
        }

        // TerraFX handles the Windows COM structure-return ABI.
        cpuHandle = ((ID3D12DescriptorHeap*)heap)->GetCPUDescriptorHandleForHeapStart()
            .ptr;

        if (cpuHandle == 0)
        {
            _ = HostRelease(value: heap);

            return RejectClearView(
                reportFailure: reportFailure,
                reason: "host CPU descriptor handle is null");
        }

        state.HostViews.Add(item: heap);

        // Host descriptors are Windows structures, not console descriptor bytes.
        var descriptorHandle = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = cpuHandle };

        if (depth)
        {
            var viewDescription = new D3D12_DEPTH_STENCIL_VIEW_DESC
            {
                Format = (DXGI_FORMAT)viewFormat,
                ViewDimension = D3D12_DSV_DIMENSION.D3D12_DSV_DIMENSION_TEXTURE2D
            };

            ((ID3D12Device*)device)->CreateDepthStencilView(
                pResource: (ID3D12Resource*)host,
                pDesc: &viewDescription,
                DestDescriptor: descriptorHandle);
        }
        else
        {
            var viewDescription = colorView.CreateHostView(format: viewFormat);

            ((ID3D12Device*)device)->CreateRenderTargetView(
                pResource: (ID3D12Resource*)host,
                pDesc: &viewDescription,
                DestDescriptor: descriptorHandle);
        }

        state.TargetViews ??= new Dictionary<(uint Kind, ulong DescriptorId), RecordedTargetView>();

        if (state.TargetViews.Count < MaximumRecordedTargetViews)
        {
            state.TargetViews.Add(
                key: key,
                value: new RecordedTargetView(
                    Resource: metadata.Resource,
                    ResourceGeneration: metadata.ResourceGeneration,
                    HostResource: host,
                    CpuHandle: cpuHandle,
                    Format: viewFormat,
                    ColorView: colorView,
                    ClearOnly: expandedView));
        }

        guestResource = metadata.Resource;

        return true;
    }

    private static bool RejectClearView(
        bool reportFailure,
        string reason)
    {
        if (reportFailure)
        {
            Console.Error.WriteLine(value: $"[graphics] target view REFUSED: {reason}.");
        }

        return false;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void ClearTarget(
        nint self,
        ulong handle,
        float* color,
        uint count,
        RECT* rects)
    {
        const uint maximumClearRectangles = 4096;
        const uint renderTargetDescriptorKind = 20;
        const uint commonState = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON;
        const uint renderTargetState = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET;

        if (color == null || count > maximumClearRectangles || (count != 0 && rects == null))
        {
            IncompleteOperation(
                self: self,
                operation: "ClearRenderTargetView",
                reason: $"valid clear arguments (handle=0x{handle:X}, colorProvided={color != null}, "
                + $"rectangleCount={count}, rectanglesProvided={rects != null})");

            return;
        }

        if (!TryResolveClear(
                self: self,
                handle: handle,
                kind: renderTargetDescriptorKind,
                host: out var resource,
                cpuHandle: out var view,
                viewFormat: out var format,
                guestResource: out var guestResource,
                colorView: out var colorView,
                allowExpandedColorView: true,
                reportFailure: true))
        {
            IncompleteOperation(
                self: self,
                operation: "ClearRenderTargetView",
                reason: "a supported host RTV");

            return;
        }

        // The guest integer clear ABI may carry raw words instead of numeric floats.
        // Positive zero is identical in both interpretations. Do not silently lose
        // nonzero integer bit patterns through the desktop float clear API.
        if (HostTextureViewFormats.IsIntegerClearFormat(format: format)
            && !HostTextureViewFormats.IsUnambiguousIntegerClear(
                values: new ReadOnlySpan<float>(
                    pointer: color,
                    length: 4)))
        {
            IncompleteOperation(
                self: self,
                operation: "ClearRenderTargetView",
                reason: "bit-exact nonzero integer clear translation");

            return;
        }

        var description = ((ResourceObject*)guestResource)->Description;
        var coversResource = colorView.CoversAllSubresources(texture: description);
        var list = Host(value: self);

        TransitionClearColorView(
            list: list,
            resource: resource,
            description: description,
            view: colorView,
            coversResource: coversResource,
            before: commonState,
            after: renderTargetState);

        RecordHostGpuCommand(
            self: self,
            operation: "ClearRenderTargetView");

        // Guest slot 52 is Windows BeginQuery, not ClearRenderTargetView.
        ((ID3D12GraphicsCommandList*)list)->ClearRenderTargetView(
            RenderTargetView: new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = view },
            ColorRGBA: color,
            NumRects: count,
            pRects: rects);

        TransitionClearColorView(
            list: list,
            resource: resource,
            description: description,
            view: colorView,
            coversResource: coversResource,
            before: renderTargetState,
            after: commonState);

        var fullClear = ClearRectanglesCoverTexture(
            count: count,
            rects: rects,
            width: Math.Max(
                val1: 1UL,
                val2: description.Width >> (int)colorView.Mip),
            height: Math.Max(
                val1: 1U,
                val2: description.Height >> (int)colorView.Mip));

        TraceTextureBacking(
            resource: (ResourceObject*)guestResource,
            operation: fullClear
                ? "ColorClearRecordedCompleteView"
                : "ColorClearRecordedPartialView");

        if (coversResource && fullClear)
        {
            StateFor(self: self)
                .RecordAttachmentWrite(resource: guestResource);
        }
        else if (!coversResource && fullClear && SupportsColorSubresourceTracking(resource: description))
        {
            var firstSubresource = colorView.Mip + colorView.FirstSlice * description.MipLevels;

            StateFor(self: self)
                .RecordAttachmentSubresourceWrite(
                    resource: guestResource,
                    firstSubresource: firstSubresource,
                    count: colorView.SliceCount,
                    stride: description.MipLevels);
        }

        if (description.MipLevels > 1 || description.DepthOrArraySize > 1 || description.SampleCount > 1)
        {
            TraceGraphicsSuccess(
                message: $"[graphics] Color clear recorded: format={format}, mip={colorView.Mip}, "
                + $"firstSlice={colorView.FirstSlice}, sliceCount={colorView.SliceCount}, "
                + $"samples={description.SampleCount}.");
        }
    }

    private static void TransitionClearColorView(
        nint list,
        nint resource,
        in ResourceDescription description,
        in RenderTargetClearView view,
        bool coversResource,
        uint before,
        uint after)
    {
        if (coversResource)
        {
            TransitionHostResource(
                list: list,
                resource: resource,
                before: before,
                after: after);

            return;
        }

        var endSlice = view.FirstSlice + view.SliceCount;

        for (var slice = view.FirstSlice; slice < endSlice; slice++)
        {
            var subresource = view.Mip + slice * description.MipLevels;

            TransitionHostResource(
                list: list,
                resource: resource,
                before: before,
                after: after,
                subresource: subresource);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void ClearDepth(
        nint self,
        ulong handle,
        uint flags,
        float depth,
        byte stencil,
        uint count,
        RECT* rects)
    {
        if (flags is 0 or > 3
            || !float.IsFinite(f: depth)
            || depth < 0
            || depth > 1
            || count > 4096
            || (count != 0 && rects == null)
            || !TryResolveClear(
                self: self,
                handle: handle,
                kind: 21,
                host: out var resource,
                cpuHandle: out var view,
                viewFormat: out var viewFormat,
                guestResource: out var guestResource))
        {
            IncompleteOperation(
                self: self,
                operation: "ClearDepthStencilView",
                reason: "a supported host DSV and clear description");

            return;
        }

        if ((flags & 2) != 0 && viewFormat is not (20 or 45))
        {
            IncompleteOperation(
                self: self,
                operation: "ClearDepthStencilView",
                reason: "a stencil-capable format");

            return;
        }

        var list = Host(value: self);

        TransitionHostResource(
            list: list,
            resource: resource,
            before: 0,
            after: 0x10);

        RecordHostGpuCommand(
            self: self,
            operation: "ClearDepthStencilView");

        // Guest slot 51 is Windows DiscardResource, not ClearDepthStencilView.
        ((ID3D12GraphicsCommandList*)list)->ClearDepthStencilView(
            DepthStencilView: new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = view },
            ClearFlags: (D3D12_CLEAR_FLAGS)flags,
            Depth: depth,
            Stencil: stencil,
            NumRects: count,
            pRects: rects);

        TransitionHostResource(
            list: list,
            resource: resource,
            before: 0x10,
            after: 0);

        var description = ((ResourceObject*)guestResource)->Description;

        var completeCoverage = ClearRectanglesCoverTexture(
            count: count,
            rects: rects,
            width: description.Width,
            height: description.Height);

        var state = StateFor(self: self);

        TraceTextureBacking(
            resource: (ResourceObject*)guestResource,
            operation: completeCoverage
                ? "DepthStencilClearRecordedCompleteView"
                : "DepthStencilClearRecordedPartialView");

        if (viewFormat is 20 or 45)
        {
            if (completeCoverage && flags == 3)
            {
                state.RecordAttachmentWrite(resource: guestResource);
            }
            else
            {
                state.RecordDepthStencilWrite(
                    resource: guestResource,
                    planes: flags,
                    completeCoverage: completeCoverage);
            }
        }
        else if (completeCoverage && (flags & 1) != 0)
        {
            state.RecordAttachmentWrite(resource: guestResource);
        }
    }

    private static bool BufferAddress(
        nint value,
        ulong offset,
        ulong bytes,
        out ulong address)
    {
        address = 0;

        if (!IsResource(value: value))
        {
            return false;
        }

        var resource = (ResourceObject*)value;

        if (resource->Description.Dimension != 1
            || resource->HostResource != 0
            || offset > resource->Description.Width
            || bytes > resource->Description.Width - offset
            || resource->Address == 0
            || offset > ulong.MaxValue - resource->Address)
        {
            return false;
        }

        address = resource->Address + offset;

        return bytes <= ulong.MaxValue - address;
    }

    private static void RecordDeferredCopy(
        nint self,
        ulong destination,
        ulong source,
        ulong bytes)
    {
        var state = StateFor(self: self);

        if (bytes == 0 || destination == source)
        {
            return;
        }

        if (bytes > MaximumDeferredCopy
            || destination == 0
            || source == 0
            || bytes > ulong.MaxValue - destination
            || bytes > ulong.MaxValue - source
            || state.MemoryBoundaries.Count >= MaximumMemoryOperations)
        {
            Environment.FailFast(message: "[graphics] Invalid deferred copy range.");
        }

        SealMemoryBoundary(
            self: self,
            state: state,
            write: null,
            wait: null,
            copy: new DeferredCopy(
                Destination: destination,
                Source: source,
                Size: bytes));
    }

    private static void ExecuteDeferredCopy(
        DeferredCopy copy,
        nint queue = 0)
    {
        if (copy.QueryReadback is { } queryReadback)
        {
            try
            {
                ExecuteNativeQueryReadback(
                    queue: queue,
                    operation: queryReadback);
            }
            catch (Exception exception)
            {
                Environment.FailFast(
                    message: $"[graphics] Native query publication failed: {exception.Message}",
                    exception: exception);
            }

            return;
        }

        if (copy.ColorReadback is { } readback)
        {
            try
            {
                ExecuteGpuColorReadback(
                    queue: queue,
                    operation: readback);
            }
            catch (Exception exception)
            {
                Environment.FailFast(
                    message: $"[graphics] IRX-COLOR-READBACK submission refused: {exception.Message}",
                    exception: exception);
            }

            return;
        }

        if (copy.SeparableFilter is { } filter)
        {
            try
            {
                ExecuteSeparableFilter(
                    queue: queue,
                    draw: filter);
            }
            catch (Exception exception)
            {
                Environment.FailFast(
                    message: $"[graphics] IRX-SEPARABLE-FILTER submission refused: {exception.Message}",
                    exception: exception);
            }

            return;
        }

        if (copy.BufferStore is { } bufferStore)
        {
            try
            {
                ExecuteNativeBufferStore(
                    queue: queue,
                    operation: bufferStore);
            }
            catch (Exception exception)
            {
                Environment.FailFast(
                    message: $"[graphics] IRX-BUFFER-STORE submission refused: {exception.Message}",
                    exception: exception);
            }

            return;
        }

        if (copy.HeapRelocation is { } relocation)
        {
            try
            {
                ExecuteHeapRelocation(
                    queue: queue,
                    operation: relocation);
            }
            catch (Exception exception)
            {
                Environment.FailFast(
                    message: $"[graphics] IRX-HEAP-RELOCATION submission refused: {exception.Message}",
                    exception: exception);
            }

            return;
        }

        if (copy.HeapCompaction is { } compaction)
        {
            try
            {
                ExecuteHeapCompaction(
                    queue: queue,
                    operation: compaction);
            }
            catch (Exception exception)
            {
                Environment.FailFast(
                    message: $"[graphics] IRX-HEAP-COMPACTION submission refused: {exception.Message}",
                    exception: exception);
            }

            return;
        }

        if (copy.RawBufferCoalescing is { } coalescing)
        {
            try
            {
                ExecuteRawBufferCoalescing(
                    queue: queue,
                    operation: coalescing);
            }
            catch (Exception exception)
            {
                Environment.FailFast(
                    message: $"[graphics] IRX-RAW-COALESCE submission refused: {exception.Message}",
                    exception: exception);
            }

            return;
        }

        if (copy.BufferInitialization is { } initialization)
        {
            try
            {
                ExecuteNativeBufferInitialization(
                    queue: queue,
                    boundary: initialization);
            }
            catch (Exception exception)
            {
                Environment.FailFast(
                    message: $"[graphics] IRX-BUFFER-INIT submission refused: {exception.Message}",
                    exception: exception);
            }

            return;
        }

        if (copy.LightingLookup is { } lighting)
        {
            try
            {
                ExecuteLightingLookup(
                    queue: queue,
                    draw: lighting);
            }
            catch (Exception exception)
            {
                Environment.FailFast(
                    message: $"[graphics] IRX-LIGHTING-LOOKUP submission refused: {exception.Message}",
                    exception: exception);
            }

            return;
        }

        if (copy.RegionSample is { } region)
        {
            try
            {
                ExecuteRegionSample(
                    queue: queue,
                    boundary: region);
            }
            catch (Exception exception)
            {
                Environment.FailFast(
                    message: $"[graphics] IRX-REGION-SAMPLE submission refused: {exception.Message}",
                    exception: exception);
            }

            return;
        }

        if (copy.BlockEncoder is { } encoder)
        {
            try
            {
                ExecuteCapturedBlockEncoder(
                    queue: queue,
                    boundary: encoder);
            }
            catch (Exception exception)
            {
                Environment.FailFast(
                    message: $"[graphics] IRX-BLOCK submission refused: {exception.Message}",
                    exception: exception);
            }

            return;
        }

        if (copy.DecorationAtlas is { } atlas)
        {
            try
            {
                ExecuteDecorationMaterialDraw(
                    queue: queue,
                    draw: atlas);
            }
            catch (Exception exception)
            {
                Environment.FailFast(
                    message: $"[graphics] IRX-ATLAS submission refused: {exception.Message}",
                    exception: exception);
            }

            return;
        }

        if (copy.DepthDownsample is { } downsample)
        {
            ExecuteMaximumDepthDownsample(
                queue: queue,
                draw: downsample);

            return;
        }

        if (copy.MipReduction is { } reduction)
        {
            ExecuteWaveMipReduction(
                queue: queue,
                boundary: reduction);

            return;
        }

        if (copy.Dilation is { } dilation)
        {
            ExecuteDecorationDilation(
                queue: queue,
                boundary: dilation);

            return;
        }

        if (copy.GpuTexture is { } gpuTexture)
        {
            ExecuteGpuTextureTransfer(
                queue: queue,
                transfer: gpuTexture);

            return;
        }

        if (copy.Texture is { } texture)
        {
            ExecuteLinearTextureTransfer(transfer: texture);

            return;
        }

        const int chunkSize = 65536;

        var scratch = ArrayPool<byte>.Shared.Rent(minimumLength: chunkSize);

        try
        {
            var backwards = copy.Destination > copy.Source && copy.Destination - copy.Source < copy.Size;

            ulong done = 0;

            fixed (byte* buffer = scratch)
            {
                while (done < copy.Size)
                {
                    var count = (nuint)Math.Min(
                        val1: chunkSize,
                        val2: copy.Size - done);

                    var offset = backwards
                        ? copy.Size - done - count
                        : done;

                    nuint transferred = 0;

                    if (ReadProcessMemory(
                            process: -1,
                            address: (void*)(nuint)(copy.Source + offset),
                            buffer: buffer,
                            size: count,
                            transferred: &transferred)
                        == 0
                        || transferred != count
                        || WriteProcessMemory(
                            process: -1,
                            address: (void*)(nuint)(copy.Destination + offset),
                            buffer: buffer,
                            size: count,
                            transferred: &transferred)
                        == 0
                        || transferred != count)
                    {
                        Environment.FailFast(
                            message: "[graphics] Deferred guest memory copy encountered an unmapped range.");
                    }

                    done += count;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(array: scratch);
        }
    }

    private static void CopyBufferCore(
        nint self,
        nint dst,
        ulong dstOffset,
        nint src,
        ulong srcOffset,
        ulong size)
    {
        if (size == 0)
        {
            return;
        }

        if (!BufferAddress(
                value: dst,
                offset: dstOffset,
                bytes: size,
                address: out var to)
            || !BufferAddress(
                value: src,
                offset: srcOffset,
                bytes: size,
                address: out var from))
        {
            IncompleteOperation(
                self: self,
                operation: "CopyBufferRegion",
                reason: "CPU-backed buffer ranges or GPU coherence");

            return;
        }

        var state = StateFor(self: self);

        state.RetainObject(value: dst);
        state.RetainObject(value: src);

        RecordDeferredCopy(
            self: self,
            destination: to,
            source: from,
            bytes: size);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void CopyBuffer(
        nint self,
        nint dst,
        ulong dstOffset,
        nint src,
        ulong srcOffset,
        ulong size)
    {
        CopyBufferCore(
            self: self,
            dst: dst,
            dstOffset: dstOffset,
            src: src,
            srcOffset: srcOffset,
            size: size);
    }

    private static void CopyWholeCore(
        nint self,
        nint dst,
        nint src)
    {
        if (!IsResource(value: dst)
            || !IsResource(value: src)
            || ((ResourceObject*)dst)->Description.Dimension != 1
            || ((ResourceObject*)src)->Description.Dimension != 1
            || ((ResourceObject*)dst)->Description.Width
            != ((ResourceObject*)src)->Description.Width)
        {
            IncompleteOperation(
                self: self,
                operation: "CopyResource",
                reason: "texture transfer or matching buffer dimensions");

            return;
        }

        CopyBufferCore(
            self: self,
            dst: dst,
            dstOffset: 0,
            src: src,
            srcOffset: 0,
            size: ((ResourceObject*)src)->Description.Width);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void CopyWhole(
        nint self,
        nint dst,
        nint src)
    {
        if ((LinearTextureTransferEnabled
                && TryRecordWholeLinearTexture(
                    self: self,
                    destination: dst,
                    source: src))
            || TryRecordWholeGpuTextureCopy(
                self: self,
                destination: dst,
                source: src))
        {
            return;
        }

        CopyWholeCore(
            self: self,
            dst: dst,
            src: src);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void CopyWholeX(
        nint self,
        nint dst,
        nint src,
        uint flags)
    {
        if (flags != 0)
        {
            IncompleteOperation(
                self: self,
                operation: "CopyResourceX",
                reason: $"supported console copy flags (flags=0x{flags:X})");

            return;
        }

        if ((LinearTextureTransferEnabled
                && TryRecordWholeLinearTexture(
                    self: self,
                    destination: dst,
                    source: src))
            || TryRecordWholeGpuTextureCopy(
                self: self,
                destination: dst,
                source: src))
        {
            return;
        }

        CopyWholeCore(
            self: self,
            dst: dst,
            src: src);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void CopyRaw(
        nint self,
        ulong dst,
        ulong src,
        ulong size,
        uint flags)
    {
        // Console raw CPU addresses; cannot yet resolve GPU-written pages.
        RecordDeferredCopy(
            self: self,
            destination: dst,
            source: src,
            bytes: size);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint AllocateListUpload(
        nint self,
        ulong size,
        ulong alignment)
    {
        var state = StateFor(self: self);

        alignment = Math.Max(
            val1: alignment,
            val2: 16UL);

        if (size == 0
            || alignment > 2UL << 20
            || (alignment & (alignment - 1)) != 0
            || size > UploadBudget
            || size > ulong.MaxValue - alignment)
        {
            return 0;
        }

        var rounded = (size + alignment - 1) & ~(alignment - 1);

        if (rounded > UploadBudget - state.UploadBytes)
        {
            return 0;
        }

        void* memory = null;

        try
        {
            memory = NativeMemory.AlignedAlloc(
                byteCount: (nuint)rounded,
                alignment: (nuint)alignment);

            if (memory == null)
            {
                return 0;
            }

            NativeMemory.Clear(
                ptr: memory,
                byteCount: (nuint)rounded);

            state.Uploads.Add(item: (nint)memory);

            state.UploadBytes += rounded;

            return (nint)memory;
        }
        catch (OutOfMemoryException)
        {
            NativeMemory.AlignedFree(ptr: memory);

            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void RecordDepthBounds(
        nint self,
        float min,
        float max)
    {
        StateFor(self: self)
            .DepthBounds = (min, max);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void IgnoreListHint(
        nint self)
    {
        _ = StateFor(self: self);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static ulong DriverHint(
        nint self,
        ulong feature,
        ulong value)
    {
        _ = StateFor(self: self);

        return 0;
    }

    // All remaining known signatures are typed, but deliberately do not issue invalid host work.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void DrawGuest(
        nint self,
        uint vertices,
        uint instances,
        uint first,
        uint firstInstance)
    {
        var state = StateFor(self: self);

        if (vertices == 0 || instances == 0)
        {
            return;
        }

        if (TryRecordEntityMaskClearDepth(
                self: self,
                state: state,
                vertices: vertices,
                instances: instances,
                first: first,
                firstInstance: firstInstance))
        {
            return;
        }

        if (TryRecordMaximumDepthDownsample(
                self: self,
                state: state,
                vertices: vertices,
                instances: instances,
                first: first,
                firstInstance: firstInstance))
        {
            return;
        }

        if (TryRecordDecorationMaterialDraw(
                self: self,
                state: state,
                vertices: vertices,
                instances: instances,
                first: first,
                firstInstance: firstInstance))
        {
            return;
        }

        if (TryRecordSeparableFilter(
                list: self,
                state: state,
                vertices: vertices,
                instances: instances,
                first: first,
                firstInstance: firstInstance))
        {
            return;
        }

        if (TryRecordLightingLookup(
                self: self,
                state: state,
                vertices: vertices,
                instances: instances,
                first: first,
                firstInstance: firstInstance))
        {
            return;
        }

        var recorded = state.Topology switch
        {
            TriangleStripTopology => TryRecordPlanarColorGuestDraw(
                self: self,
                vertices: vertices,
                instances: instances,
                first: first,
                firstInstance: firstInstance),
            RectangleRectangleTopology => TryRecordTexturedGuestDraw(
                    self: self,
                    vertices: vertices,
                    instances: instances,
                    first: first,
                    firstInstance: firstInstance)
                || TryRecordRectangleGuestDraw(
                    self: self,
                    vertices: vertices,
                    instances: instances,
                    first: first,
                    firstInstance: firstInstance),
            var _ => TryRecordVertexFetchGuestDraw(
                self: self,
                vertices: vertices,
                instances: instances,
                first: first,
                firstInstance: firstInstance)
        };

        if (recorded)
        {
            return;
        }

        CaptureBlockedDraw(
            self: self,
            indexed: false,
            count: vertices,
            instances: instances,
            first: first,
            baseVertex: 0,
            firstInstance: firstInstance);

        IncompleteOperation(
            self: self,
            operation: "DrawInstanced",
            reason: "translated graphics pipeline and native descriptor bindings");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void DrawIndexedGuest(
        nint self,
        uint indices,
        uint instances,
        uint first,
        int baseVertex,
        uint firstInstance)
    {
        if (indices == 0 || instances == 0)
        {
            _ = StateFor(self: self);

            return;
        }

        if (TryRecordIndexedUi(
                self: self,
                indices: indices,
                instances: instances,
                first: first,
                baseVertex: baseVertex,
                firstInstance: firstInstance))
        {
            return;
        }

        // Both rectangle and triangle-list paths validate their shader and IA contracts.
        if (StateFor(self: self)
                .Topology is RectangleRectangleTopology or 4
            && TryRecordRectangleGuestDraw(
                self: self,
                vertices: indices,
                instances: instances,
                first: first,
                firstInstance: firstInstance,
                indexed: true,
                baseVertex: baseVertex))
        {
            return;
        }

        CaptureBlockedDraw(
            self: self,
            indexed: true,
            count: indices,
            instances: instances,
            first: first,
            baseVertex: baseVertex,
            firstInstance: firstInstance);

        IncompleteOperation(
            self: self,
            operation: "DrawIndexedInstanced",
            reason: "translated graphics pipeline and index buffer binding");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void DispatchGuest(
        nint self,
        uint coordinateX,
        uint coordinateY,
        uint coordinateZ)
    {
        if (coordinateX == 0 || coordinateY == 0 || coordinateZ == 0)
        {
            _ = StateFor(self: self);

            return;
        }

        if (TryRecordColorLutCompute(
                self: self,
                coordinateX: coordinateX,
                coordinateY: coordinateY,
                coordinateZ: coordinateZ))
        {
            return;
        }

        CaptureCompute(
            self: self,
            coordinateX: coordinateX,
            coordinateY: coordinateY,
            coordinateZ: coordinateZ);

        IncompleteOperation(
            self: self,
            operation: "Dispatch",
            reason: "translated compute pipeline and native descriptor bindings");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void CopyTextureGuest(
        nint self,
        nint dst,
        uint coordinateX,
        uint coordinateY,
        uint coordinateZ,
        nint src,
        nint box)
    {
        if (TryRecordTextureCopyCore(
                self: self,
                destination: dst,
                x: coordinateX,
                y: coordinateY,
                z: coordinateZ,
                source: src,
                box: box))
        {
            return;
        }

        TraceCopyTextureRefusal(
            destination: dst,
            x: coordinateX,
            y: coordinateY,
            z: coordinateZ,
            source: src,
            box: box,
            flags: 0);

        IncompleteOperation(
            self: self,
            operation: "CopyTextureRegion",
            reason: "unsupported texture layout, copy ABI or resource coherence");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void ResolveGuest(
        nint self,
        nint dst,
        uint dstSub,
        nint src,
        uint srcSub,
        uint format)
    {
        if (TryRecordGpuTextureResolve(
                self: self,
                destination: dst,
                destinationSubresource: dstSub,
                source: src,
                sourceSubresource: srcSub,
                format: format))
        {
            return;
        }

        IncompleteOperation(
            self: self,
            operation: "ResolveSubresource",
            reason: $"a supported whole color resolve (format={format}, sourceSubresource={srcSub}, "
            + $"destinationSubresource={dstSub})");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void BeginGuestQuery(
        nint self,
        nint heap,
        uint kind,
        uint index)
    {
        if (!TryRecordNativeQuery(
                self: self,
                heap: heap,
                kind: kind,
                index: index,
                begin: true))
        {
            IncompleteOperation(
                self: self,
                operation: "BeginQuery",
                reason: "supported native query kind, live recording and complete query semantics");
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void EndGuestQuery(
        nint self,
        nint heap,
        uint kind,
        uint index)
    {
        if (!TryRecordNativeQuery(
                self: self,
                heap: heap,
                kind: kind,
                index: index,
                begin: false))
        {
            IncompleteOperation(
                self: self,
                operation: "EndQuery",
                reason: "supported native query kind, live recording and complete query semantics");
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void ResolveGuestQuery(
        nint self,
        nint heap,
        uint kind,
        uint first,
        uint count,
        nint buffer,
        ulong offset)
    {
        if (!TryRecordNativeQueryResolve(
                self: self,
                heap: heap,
                kind: kind,
                first: first,
                count: count,
                buffer: buffer,
                offset: offset))
        {
            IncompleteOperation(
                self: self,
                operation: "ResolveQueryData",
                reason: "initialized native query slots and authoritative private CPU destination");
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void IndirectGuest(
        nint self,
        nint signature,
        uint max,
        nint arguments,
        ulong offset,
        nint count,
        ulong countOffset)
    {
        if (max == 0)
        {
            _ = StateFor(self: self);

            return;
        }

        if (TryRecordIndirectDispatch(
                list: self,
                signature: signature,
                max: max,
                arguments: arguments,
                offset: offset,
                count: count,
                countOffset: countOffset))
        {
            return;
        }

        CaptureIndirectCommand(
            list: self,
            signature: signature,
            max: max,
            arguments: arguments,
            offset: offset,
            count: count,
            countOffset: countOffset);

        IncompleteOperation(
            self: self,
            operation: "ExecuteIndirect",
            reason: "translated command signatures and pipeline execution");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void DispatchGuestX(
        nint self,
        uint coordinateX,
        uint coordinateY,
        uint coordinateZ,
        uint flags)
    {
        if (flags == 0 && (coordinateX == 0 || coordinateY == 0 || coordinateZ == 0))
        {
            _ = StateFor(self: self);

            return;
        }

        if (TryRecordColorLutCompute(
                self: self,
                coordinateX: coordinateX,
                coordinateY: coordinateY,
                coordinateZ: coordinateZ,
                flags: flags))
        {
            return;
        }

        CaptureCompute(
            self: self,
            coordinateX: coordinateX,
            coordinateY: coordinateY,
            coordinateZ: coordinateZ,
            flags: flags);

        IncompleteOperation(
            self: self,
            operation: "DispatchX",
            reason: "translated compute pipeline and console dispatch flags");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void CopyTextureGuestX(
        nint self,
        nint dst,
        uint coordinateX,
        uint coordinateY,
        uint coordinateZ,
        nint src,
        nint box,
        uint flags)
    {
        if (flags == 0
            && TryRecordTextureCopyCore(
                self: self,
                destination: dst,
                x: coordinateX,
                y: coordinateY,
                z: coordinateZ,
                source: src,
                box: box))
        {
            return;
        }

        TraceCopyTextureRefusal(
            destination: dst,
            x: coordinateX,
            y: coordinateY,
            z: coordinateZ,
            source: src,
            box: box,
            flags: flags);

        IncompleteOperation(
            self: self,
            operation: "CopyTextureRegionX",
            reason: "texture upload/readback and resource coherence");
    }

    private static bool TryRecordTextureCopyCore(
        nint self,
        nint destination,
        uint x,
        uint y,
        uint z,
        nint source,
        nint box)
    {
        return TryRecordBlockMipCopy(
                self: self,
                destination: destination,
                x: x,
                y: y,
                z: z,
                source: source,
                box: box)
            || TryRecordBlockRegionCopy(
                self: self,
                destination: destination,
                x: x,
                y: y,
                z: z,
                source: source,
                box: box)
            || TryRecordDepthStencilPlaneCopy(
                self: self,
                destination: destination,
                x: x,
                y: y,
                z: z,
                source: source,
                box: box)
            || TryRecordGpuMipCopy(
                self: self,
                destination: destination,
                coordinateX: x,
                coordinateY: y,
                coordinateZ: z,
                source: source,
                box: box)
            || TryRecordGpuColorRegionCopy(
                self: self,
                destination: destination,
                x: x,
                y: y,
                z: z,
                source: source,
                box: box)
            || TryRecordGpuColorReadback(
                self: self,
                destination: destination,
                x: x,
                y: y,
                z: z,
                source: source,
                box: box)
            || TryRecordConsoleLinearTextureTransfer(
                self: self,
                destination: destination,
                x: x,
                y: y,
                z: z,
                source: source,
                box: box)
            || (LinearTextureTransferEnabled
                && TryRecordLinearTextureTransfer(
                    self: self,
                    destination: destination,
                    coordinateX: x,
                    coordinateY: y,
                    coordinateZ: z,
                    source: source,
                    box: box));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void MeshGuestX(
        nint self,
        uint coordinateX,
        ulong flags,
        ulong indirect,
        ulong payload)
    {
        IncompleteOperation(
            self: self,
            operation: "DispatchMeshX",
            reason: "translated mesh pipeline and indirect payload");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void MeshGuest(
        nint self,
        uint groupCountX,
        uint groupCountY,
        uint groupCountZ)
    {
        if (groupCountX == 0 || groupCountY == 0 || groupCountZ == 0)
        {
            _ = StateFor(self: self);

            return;
        }

        if (TryRecordMeshStencil(
                self: self,
                x: groupCountX,
                y: groupCountY,
                z: groupCountZ))
        {
            return;
        }

        CaptureBlockedMeshDispatch(
            self: self,
            groupCountX: groupCountX,
            groupCountY: groupCountY,
            groupCountZ: groupCountZ);

        IncompleteOperation(
            self: self,
            operation: "DispatchMesh",
            reason: "translated mesh pipeline");
    }

    private static void RegisterCommandOperations(
        nint* table,
        bool newer)
    {
        var shift = newer
            ? 2
            : 0;

        table[12] =
            (nint)(delegate* unmanaged[Stdcall]<nint, uint, uint, uint, uint, void>)&DrawGuest;

        table[13] =
            (nint)(delegate* unmanaged[Stdcall]<nint, uint, uint, uint, int, uint, void>)&DrawIndexedGuest;

        table[14] =
            (nint)(delegate* unmanaged[Stdcall]<nint, uint, uint, uint, void>)&DispatchGuest;

        table[15] =
            (nint)(delegate* unmanaged[Stdcall]<nint, nint, ulong, nint, ulong, ulong, void>)&CopyBuffer;

        table[GuestCopyTextureRegionSlot] =
            (nint)(delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, nint, nint, void>)&CopyTextureGuest;

        table[17] =
            (nint)(delegate* unmanaged[Stdcall]<nint, nint, nint, void>)&CopyWhole;

        table[GuestResolveSubresourceSlot] =
            (nint)(delegate* unmanaged[Stdcall]<nint, nint, uint, nint, uint, uint, void>)&ResolveGuest;

        table[28] =
            (nint)(delegate* unmanaged[Stdcall]<nint, nint, uint, uint, void>)&BeginGuestQuery;

        table[29] =
            (nint)(delegate* unmanaged[Stdcall]<nint, nint, uint, uint, void>)&EndGuestQuery;

        table[30] =
            (nint)(delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, nint, ulong, void>)&ResolveGuestQuery;

        table[51] =
            (nint)(delegate* unmanaged[Stdcall]<nint, ulong, uint, float, byte, uint, RECT*, void>)&ClearDepth;

        table[GuestClearRenderTargetSlot] =
            (nint)(delegate* unmanaged[Stdcall]<nint, ulong, float*, uint, RECT*, void>)&ClearTarget;

        table[59 + shift] =
            (nint)(delegate* unmanaged[Stdcall]<nint, nint, uint, nint, ulong, nint, ulong, void>)&IndirectGuest;

        table[60 + shift] = (nint)(delegate* unmanaged[Stdcall]<nint, ulong, ulong, ulong, uint, void>)&CopyRaw;

        table[68 + shift] = (nint)(delegate* unmanaged[Stdcall]<nint, float, float, void>)&RecordDepthBounds;

        table[73 + shift] = (nint)(delegate* unmanaged[Stdcall]<nint, void>)&IgnoreListHint;

        table[78 + shift] = (nint)(delegate* unmanaged[Stdcall]<nint, uint, uint, uint, uint, void>)&DispatchGuestX;

        table[83 + shift] =
            (nint)(delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, nint, nint, uint, void>)
            &CopyTextureGuestX;

        table[84 + shift] = (nint)(delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)&CopyWholeX;

        table[98 + shift] = (nint)(delegate* unmanaged[Stdcall]<nint, uint, ulong, ulong, ulong, void>)&MeshGuestX;

        table[99 + shift] = (nint)(delegate* unmanaged[Stdcall]<nint, ulong, ulong, ulong>)&DriverHint;

        table[124 + shift] = (nint)(delegate* unmanaged[Stdcall]<nint, void>)&IgnoreListHint;

        table[127 + shift] = (nint)(delegate* unmanaged[Stdcall]<nint, uint, uint, uint, void>)&MeshGuest;

        if (!newer)
        {
            return;
        }

        table[142] = (nint)(delegate* unmanaged[Stdcall]<nint, void>)&IgnoreListHint;

        table[148] = (nint)(delegate* unmanaged[Stdcall]<nint, ulong, ulong, nint>)&AllocateListUpload;
    }

    private static void ValidateKnownListRegistration()
    {
        foreach (var slot in ListMethods.Keys)
        {
            var newer = slot >= 59
                ? slot + 2
                : slot;

            if (((nint*)_listOld)[slot] == MissingAddress(index: slot)
                || ((nint*)_listNew)[newer] == MissingAddress(index: newer))
            {
                throw new InvalidOperationException(message: $"Known list slot 0x{slot * 8:X} is not registered.");
            }
        }

        foreach (var slot in new[] { 142, 146, 148 }
                     .Where(
                         predicate: static slot =>
                             ((nint*)_listNew)[slot] == MissingAddress(index: slot)))
        {
            throw new InvalidOperationException(message: $"Known new list slot 0x{slot * 8:X} is not registered.");
        }
    }

    private static string? CommandOperationsStatus(
        string kind,
        int slot)
    {
        if (kind is not ("list-old" or "list-new"))
        {
            return null;
        }

        if (kind != "list-new")
        {
            return slot switch
            {
                51 or 52 => "registered-limited-host-clear",
                15 or 17 or 60 or 84 => "registered-cpu-deferred-copy",
                68 => "registered-cpu-state-only",
                73 or 99 or 124 => "registered-optional-noop",
                12 => "registered-experimental-host-draw",
                13 or 14 or 16 or 19 or 28 or 29 or 30 or 59 or 78 or 83 or 98 or 127 =>
                    "registered-execution-blocked",
                var _ => null
            };
        }

        switch (slot)
        {
            case 142:

                return "registered-optional-noop";

            case 148:

                return "registered-cpu-only";

            case >= 61:

                slot -= 2;

                break;

            case >= 59:

                return null;
        }

        return slot switch
        {
            51 or 52 => "registered-limited-host-clear",
            15 or 17 or 60 or 84 => "registered-cpu-deferred-copy",
            68 => "registered-cpu-state-only",
            73 or 99 or 124 => "registered-optional-noop",
            12 => "registered-experimental-host-draw",
            13 or 14 or 16 or 19 or 28 or 29 or 30 or 59 or 78 or 83 or 98 or 127 =>
                "registered-execution-blocked",
            var _ => null
        };
    }

    internal static nint RecordHostClearProbe(
        nint device,
        nint list,
        uint resourceFormat = 28,
        uint viewFormat = 0,
        float red = 1.0f)
    {
        var state = StateFor(self: list);

        var backing = NativeMemory.AlignedAlloc(
            byteCount: (nuint)ResourcePage,
            alignment: (nuint)ResourcePage);

        if (backing == null)
        {
            throw new OutOfMemoryException();
        }

        state.Uploads.Add(item: (nint)backing);

        var description = new ResourceDescription
        {
            Dimension = 3,
            Width = 4,
            Height = 4,
            DepthOrArraySize = 1,
            MipLevels = 1,
            Format = resourceFormat,
            SampleCount = 1,
            Flags = resourceFormat == 29
                ? 0xC00001U
                : 1U
        };

        var iid = ResourceId;

        nint guest = 0;

        var create =
            (delegate* unmanaged[Stdcall]<nint, ulong, ResourceDescription*, uint, nint, Guid*, nint*, int>)Slot(
                value: device,
                index: 133);

        CheckHostResult(
            resultCode: create(
                device,
                (ulong)backing,
                &description,
                0,
                0,
                &iid,
                &guest),
            operation: "Clear probe guest texture");

        try
        {
            var descriptor = stackalloc byte[128];

            var rtv = (delegate* unmanaged[Stdcall]<nint, nint, uint*, ulong, void>)Slot(
                value: device,
                index: 20);

            var view = stackalloc uint[6] { viewFormat, 4, 0, 0, 0, 0 };

            rtv(
                device,
                guest,
                viewFormat == 0
                    ? null
                    : view,
                (ulong)descriptor);

            var target = (ulong)descriptor;

            var bind = (delegate* unmanaged[Stdcall]<nint, uint, ulong*, int, ulong*, void>)Slot(
                value: list,
                index: RenderTargetsSlot);

            bind(
                list,
                1,
                &target,
                0,
                null);

            if (!state.Owned.Contains(item: guest) || ((ResourceObject*)guest)->HostResource != 0)
            {
                throw new InvalidOperationException(
                    message: "Binding must retain the guest target without allocating a host texture.");
            }

            if (!TryResolveClear(
                    self: list,
                    handle: target,
                    kind: 20,
                    host: out var firstHost,
                    cpuHandle: out var firstHandle,
                    viewFormat: out var _)
                || firstHost == 0)
            {
                throw new InvalidOperationException(message: "Clear probe failed to resolve a target descriptor.");
            }

            var viewsBeforeClear = state.HostViews.Count;

            if (resourceFormat == 29 && viewFormat == 28)
            {
                view[0] = 29;

                rtv(
                    device,
                    guest,
                    view,
                    (ulong)descriptor);

                if (!TryResolveClear(
                        self: list,
                        handle: (ulong)descriptor,
                        kind: 20,
                        host: out var rewrittenHost,
                        cpuHandle: out var rewrittenHandle,
                        viewFormat: out var rewrittenFormat)
                    || rewrittenHost != firstHost
                    || rewrittenHandle == firstHandle
                    || rewrittenFormat != 29
                    || state.HostViews.Count != viewsBeforeClear + 1)
                {
                    throw new InvalidOperationException(
                        message: "Clear probe reused a stale descriptor after a guest slot rewrite.");
                }

                view[0] = viewFormat;

                rtv(
                    device,
                    guest,
                    view,
                    (ulong)descriptor);

                viewsBeforeClear = state.HostViews.Count;
            }

            var color = stackalloc float[4] { red, 0, 1, 1 };

            var clear = (delegate* unmanaged[Stdcall]<nint, ulong, float*, uint, RECT*, void>)Slot(
                value: list,
                index: 52);

            clear(
                list,
                (ulong)descriptor,
                color,
                0,
                null);

            var host = ((ResourceObject*)guest)->HostResource;

            if (host != firstHost
                || state.HostViews.Count != viewsBeforeClear
                || ((ResourceObject*)guest)->Description.Format != resourceFormat)
            {
                throw new InvalidOperationException(message: "Clear probe did not reuse the original host RTV.");
            }

            nint readback = 0;

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: 1024),
                    heapKind: 3,
                    state: CopyDestination,
                    output: &readback),
                operation: "Clear probe readback");

            state.HostViews.Add(item: readback);

            var from = new ClearProbeCopyLocation { Resource = host };

            var destination = new ClearProbeCopyLocation
            {
                Resource = readback,
                Kind = 1,

                // Raw RGBA8 bits; the copy does not perform color conversion.
                Format = 28,
                Width = 4,
                Height = 4,
                Depth = 1,
                Pitch = 256
            };

            var command = Host(value: list);

            TransitionHostResource(
                list: command,
                resource: host,
                before: 0,
                after: CopySource);

            RecordHostGpuCommand(
                self: list,
                operation: "ProbeCopyTextureRegion");

            ((delegate* unmanaged[Stdcall]<nint, ClearProbeCopyLocation*, uint, uint, uint, ClearProbeCopyLocation*,
                void*, void>)Slot(
                value: command,
                index: 16))(
                command,
                &destination,
                0,
                0,
                0,
                &from,
                null);

            TransitionHostResource(
                list: command,
                resource: host,
                before: CopySource,
                after: 0);

            return readback;
        }
        finally
        {
            _ = Drop(value: guest);
        }
    }

    internal static void VerifyHostClearProbe(
        nint readback,
        byte expectedRed = 255,
        int tolerance = 0)
    {
        var range = new HostRange { End = 1024 };

        void* mapped = null;

        CheckHostResult(
            resultCode: ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(
                value: readback,
                index: 8))(
                readback,
                0,
                &range,
                &mapped),
            operation: "Map clear probe readback");

        try
        {
            if (mapped == null)
            {
                throw new InvalidOperationException(message: "GPU clear readback mapping returned null.");
            }

            // Verify every pixel in the small authored target.
            for (var coordinateY = 0; coordinateY < 4; coordinateY++)
            {
                for (var coordinateX = 0; coordinateX < 4; coordinateX++)
                {
                    var pixel = (byte*)mapped + coordinateY * 256 + coordinateX * 4;

                    if (Math.Abs(value: pixel[0] - expectedRed) > tolerance
                        || pixel[1] != 0
                        || pixel[2] != 255
                        || pixel[3] != 255)
                    {
                        throw new InvalidOperationException(
                            message:
                            $"GPU clear readback differs: expected R={expectedRed} +/- {tolerance}, G=0, B=255, A=255; "
                            + $"actual={pixel[0]},{pixel[1]},{pixel[2]},{pixel[3]}.");
                    }
                }
            }
        }
        finally
        {
            var written = default(HostRange);

            ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)Slot(
                value: readback,
                index: 9))(
                readback,
                0,
                &written);
        }

        Console.WriteLine(
            value:
            $"[graphics-probe] Native RTV clear and readback passed (16 RGBA8 pixels; R={expectedRed} +/- {tolerance}).");
    }

    private static void VerifyKnownListOperations()
    {
        ValidateKnownListRegistration();

        VerifyDrawEvidence();

        var list = (nint)NativeMemory.AllocZeroed(byteCount: 0x980);

        try
        {
            ((GraphicsObjectHeader*)list)->Table = _listNew;

            LiveObjects[key: list] = _listNew;

            var allocate = (delegate* unmanaged[Stdcall]<nint, ulong, ulong, nint>)Slot(
                value: list,
                index: 148);

            var memory = allocate(
                list,
                128,
                256);

            if (memory == 0
                || (nuint)memory % 256 != 0
                || allocate(
                    list,
                    64,
                    48)
                != 0)
            {
                throw new InvalidOperationException(message: "List-owned upload allocation ABI failed.");
            }

            var data = new Span<byte>(
                pointer: (void*)memory,
                length: 128);

            for (var index = 0; index < data.Length; index++)
            {
                data[index: index] = (byte)index;
            }

            var copy = (delegate* unmanaged[Stdcall]<nint, ulong, ulong, ulong, uint, void>)Slot(
                value: list,
                index: 62);

            copy(
                list,
                (ulong)memory + 8,
                (ulong)memory,
                64,
                0);

            if (data[index: 8] != 8
                || StateFor(self: list)
                    .MemoryBoundaries.Count
                != 1
                || StateFor(self: list)
                    .MemoryBoundaries[index: 0].Copy is not { } deferred)
            {
                throw new InvalidOperationException(
                    message: "Deferred copy executed during recording or was not registered.");
            }

            ExecuteDeferredCopy(copy: deferred);

            for (var index = 0; index < 64; index++)
            {
                if (data[index: index + 8] != index)
                {
                    throw new InvalidOperationException(message: "Overlapping deferred copy failed.");
                }
            }
        }
        finally
        {
            ReleaseCommandState(self: list);

            _ = LiveObjects.TryRemove(
                key: list,
                value: out var _);

            NativeMemory.Free(ptr: (void*)list);
        }

        Console.WriteLine(
            value:
            "[graphics-probe] Known command-list registration, aligned upload ownership and deferred overlapping copy passed (CPU only).");
    }
}
