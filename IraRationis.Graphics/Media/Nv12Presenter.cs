// /*
//  * @file Nv12Presenter.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Media\Nv12Presenter.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Diagnostics;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Media.Models;
using IraRationis.Graphics.Presentation.Models;
using IraRationis.Graphics.Resources.Models;
using TerraFX.Interop.DirectX;
using GraphicsDevice = IraRationis.Graphics.ConsoleGraphicsDevice.ConsoleGraphicsDevice;

namespace IraRationis.Graphics.Media;

/// <summary>Thread-affine, bounded host NV12 presenter. No guest resource state is published.</summary>
public sealed unsafe class Nv12Presenter : IDisposable
{
    private const int BufferCount = 3;

    private readonly EventWaitHandle _completion = new(
        initialState: false,
        mode: EventResetMode.AutoReset);

    private readonly Nv12Frame[] _frames = [new(), new(), new()];

    private readonly int _height;

    private readonly int _owner = Environment.CurrentManagedThreadId;

    private readonly D3D12_PLACED_SUBRESOURCE_FOOTPRINT[] _planes = new D3D12_PLACED_SUBRESOURCE_FOOTPRINT[2];

    private readonly TextWriter _report;

    private readonly MediaGpuContext? _sharedContext;

    private readonly int _width;

    private ulong _colorBytes, _nextFence;

    private D3D12_PLACED_SUBRESOURCE_FOOTPRINT _colorLayout;

    private ulong _copyBytes;

    private nint _copyQueue, _copyFence;

    private long _copySubmissions, _copyWaits;

    private nint _device, _queue, _fence, _root, _pipeline, _chain;

    private bool _disposed;

    private long _submitted, _presented, _waitCount, _waitTicks, _submitTicks;

    private int _uploadBytes;

    public Nv12Presenter(
        nint window,
        int width,
        int height,
        TextWriter report,
        MediaGpuContext? sharedContext = null)
    {
        _sharedContext = sharedContext;

        _width = width;

        _height = height;

        _report = report;

        try
        {
            ArgumentNullException.ThrowIfNull(argument: report);

            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException(message: "D3D12 requires Windows.");
            }

            if (width is < 2 or > 3840 || height is < 2 or > 2160 || (width & 1) != 0 || (height & 1) != 0)
            {
                throw new ArgumentOutOfRangeException(
                    paramName: nameof(width),
                    message: "Even positive NV12 dimensions required.");
            }

            if (window == 0
                || GraphicsDevice.IsPresentationWindow(window: window) == 0
                || GraphicsDevice.GetWindowThreadProcessId(
                    window: window,
                    process: out var process)
                == 0
                || process != (uint)Environment.ProcessId)
            {
                throw new ArgumentException(
                    message: "An owned host window is required.",
                    paramName: nameof(window));
            }

            Initialize(window: window);
        }
        catch
        {
            ReleaseObjects();

            _completion.Dispose();

            throw;
        }
    }

    public void Dispose()
    {
        CheckThread();

        if (_disposed)
        {
            return;
        }

        _disposed = true;

        Wait(value: _nextFence);

        try
        {
            var average = _submitted == 0
                ? 0
                : _submitTicks * 1000.0 / Stopwatch.Frequency / _submitted;

            var wait = _waitTicks * 1000.0 / Stopwatch.Frequency;

            _report.WriteLine(
                value: $"[media] IRX-R43: submitted={_submitted}; presented={_presented}; "
                + $"fence={_nextFence}; blockingWaits={_waitCount}; waitMs={wait:F3}; "
                + $"meanSubmitWallMs={average:F3}; readbackBytes=0.");

            _report.WriteLine(
                value: $"[media] IRX-R49: copySubmissions={_copySubmissions}; gpuQueueWaits={_copyWaits}; "
                + $"activePixelBytes={_copyBytes}; copyCpuWaits=0.");
        }
        finally
        {
            ReleaseObjects();

            _completion.Dispose();
        }
    }

    private void Initialize(
        nint window)
    {
        if (sizeof(ResourceDescription) != sizeof(D3D12_RESOURCE_DESC)
            || sizeof(TextureCopyLocation) != sizeof(D3D12_TEXTURE_COPY_LOCATION)
            || sizeof(VideoPlaneView) != sizeof(D3D12_SHADER_RESOURCE_VIEW_DESC))
        {
            throw new InvalidOperationException(message: "Unexpected D3D12 interop structure size.");
        }

        if (_sharedContext is not null)
        {
            _sharedContext.AcquireDeviceQueue(
                device: out _device,
                queue: out _queue);
        }
        else
        {
            var deviceId = GraphicsDevice.DeviceId;
            var device = nint.Zero;

            var resultCode = GraphicsDevice.D3D12CreateDevice(
                adapter: 0,
                level: 0xC000,
                iid: &deviceId,
                output: &device);

            _device = device;

            GraphicsDevice.CheckHostResult(
                resultCode: resultCode,
                operation: "R43 device");

            GraphicsDevice.RequireHostObject(
                value: _device,
                name: "device");

            var queueDescription = default(D3D12_COMMAND_QUEUE_DESC);
            var queueId = GraphicsDevice.QueueId;
            var queue = nint.Zero;

            var createQueue =
                (delegate* unmanaged[Stdcall]<nint, D3D12_COMMAND_QUEUE_DESC*, Guid*, nint*, int>)GraphicsDevice.Slot(
                    value: _device,
                    index: 8);

            resultCode = createQueue(
                _device,
                &queueDescription,
                &queueId,
                &queue);

            _queue = queue;

            GraphicsDevice.CheckHostResult(
                resultCode: resultCode,
                operation: "R43 queue");

            GraphicsDevice.RequireHostObject(
                value: _queue,
                name: "queue");
        }

        var nativeDevice = (ID3D12Device*)_device;
        var fenceId = GraphicsDevice.FenceId;
        var fence = nint.Zero;

        var createFence =
            (delegate* unmanaged[Stdcall]<nint, ulong, uint, Guid*, nint*, int>)GraphicsDevice.Slot(
                value: _device,
                index: 36);

        var fenceResult = createFence(
            _device,
            0,
            0,
            &fenceId,
            &fence);

        _fence = fence;

        GraphicsDevice.CheckHostResult(
            resultCode: fenceResult,
            operation: "R43 fence");

        GraphicsDevice.RequireHostObject(
            value: _fence,
            name: "fence");

        if (Environment.GetEnvironmentVariable(variable: "IRX_HOST_MEDIA_COPY_QUEUE") == "1")
        {
            InitializeCopyQueue();
        }

        var description = new ResourceDescription
        {
            Dimension = 3,
            Width = (ulong)_width,
            Height = (uint)_height,
            DepthOrArraySize = 1,
            MipLevels = 1,
            Format = 103,
            SampleCount = 1
        };

        var layouts = stackalloc D3D12_PLACED_SUBRESOURCE_FOOTPRINT[2];
        var rows = stackalloc uint[2];
        var rowBytes = stackalloc ulong[2];
        var total = 0UL;

        nativeDevice->GetCopyableFootprints(
            pResourceDesc: (D3D12_RESOURCE_DESC*)&description,
            FirstSubresource: 0,
            NumSubresources: 2,
            BaseOffset: 0,
            pLayouts: layouts,
            pNumRows: rows,
            pRowSizeInBytes: rowBytes,
            pTotalBytes: &total);

        var yEnd =
            GraphicsDevice.ValidateTextureFootprint(
                layout: layouts[0],
                rows: rows[0],
                rowBytes: rowBytes[0],
                width: _width,
                expectedRows: _height);

        var uvEnd =
            GraphicsDevice.ValidateTextureFootprint(
                layout: layouts[1],
                rows: rows[1],
                rowBytes: rowBytes[1],
                width: _width,
                expectedRows: _height / 2);

        var upload = Math.Max(
            val1: total,
            val2: Math.Max(
                val1: yEnd,
                val2: uvEnd));

        if (layouts[0].Offset != 0 || layouts[1].Offset < yEnd || upload > 64UL * 1024 * 1024)
        {
            throw new InvalidDataException(message: "R43 invalid plane footprints.");
        }

        _planes[0] = layouts[0];

        _planes[1] = layouts[1];

        _uploadBytes = checked((int)upload);

        // Query the output footprint as well. Shader writes directly into this pitched GPU buffer.
        var color = description;

        color.Format = 87; // B8G8R8A8_UNORM

        var colorLayout = default(D3D12_PLACED_SUBRESOURCE_FOOTPRINT);
        var colorRows = 0U;
        var colorRowBytes = 0UL;
        var colorTotal = 0UL;

        nativeDevice->GetCopyableFootprints(
            pResourceDesc: (D3D12_RESOURCE_DESC*)&color,
            FirstSubresource: 0,
            NumSubresources: 1,
            BaseOffset: 0,
            pLayouts: &colorLayout,
            pNumRows: &colorRows,
            pRowSizeInBytes: &colorRowBytes,
            pTotalBytes: &colorTotal);

        var colorEnd =
            GraphicsDevice.ValidateTextureFootprint(
                layout: colorLayout,
                rows: colorRows,
                rowBytes: colorRowBytes,
                width: checked(_width * 4),
                expectedRows: _height);

        _colorLayout = colorLayout;

        _colorBytes = Math.Max(
            val1: colorTotal,
            val2: colorEnd);

        if (_colorLayout.Offset != 0 || _colorBytes > 64UL * 1024 * 1024)
        {
            throw new InvalidDataException(message: "R43 invalid BGRA footprint.");
        }

        var shader = GraphicsDevice.Nv12ConversionShader.Replace(
            oldValue: "(id.y * width + id.x) * 4",
            newValue: FormattableString.Invariant(
                formattable: $"id.y * {_colorLayout.Footprint.RowPitch}u + id.x * 4u"),
            comparisonType: StringComparison.Ordinal);

        if (_sharedContext is not null)
        {
            _sharedContext.AcquirePipeline(
                shader: shader,
                root: out _root,
                pipeline: out _pipeline);
        }
        else
        {
            GraphicsDevice.CreateNv12ConversionPipeline(
                device: _device,
                report: _report,
                root: out _root,
                pipeline: out _pipeline,
                shaderSource: shader);
        }

        if (_sharedContext is not null)
        {
            _report.WriteLine(value: "[media] IRX-R44: presenter uses shared host device, queue and pipeline cache.");
        }

        CreateSwapChain(window: window);

        for (var index = 0; index < BufferCount; index++)
        {
            InitializeFrame(
                frame: _frames[index],
                index: (uint)index,
                description: description);
        }

        _report.WriteLine(value: $"[media] IRX-R49: copyQueue={_copyQueue != 0}; directQueue=1; slots={BufferCount}.");

        _report.WriteLine(
            value: $"[media] IRX-R43: persistent device=1; queue=1; pipeline=1; slots={BufferCount}; "
            + $"size={_width}x{_height}; uploadBytesPerSlot={_uploadBytes}; colorBytesPerSlot={_colorBytes}; "
            + $"colorPitch={_colorLayout.Footprint.RowPitch}; readback=False.");
    }

    private void InitializeCopyQueue()
    {
        var description = default(D3D12_COMMAND_QUEUE_DESC);

        description.Type = (D3D12_COMMAND_LIST_TYPE)3; // COPY
        var queueId = GraphicsDevice.QueueId;
        var queue = nint.Zero;

        var createQueue =
            (delegate* unmanaged[Stdcall]<nint, D3D12_COMMAND_QUEUE_DESC*, Guid*, nint*, int>)GraphicsDevice.Slot(
                value: _device,
                index: 8);

        var resultCode = createQueue(
            _device,
            &description,
            &queueId,
            &queue);

        _copyQueue = queue;

        GraphicsDevice.CheckHostResult(
            resultCode: resultCode,
            operation: "R49 copy queue");

        GraphicsDevice.RequireHostObject(
            value: _copyQueue,
            name: "copy queue");

        var fenceId = GraphicsDevice.FenceId;
        var fence = nint.Zero;

        var createFence =
            (delegate* unmanaged[Stdcall]<nint, ulong, uint, Guid*, nint*, int>)GraphicsDevice.Slot(
                value: _device,
                index: 36);

        resultCode = createFence(
            _device,
            0,
            0,
            &fenceId,
            &fence);

        _copyFence = fence;

        GraphicsDevice.CheckHostResult(
            resultCode: resultCode,
            operation: "R49 copy fence");

        GraphicsDevice.RequireHostObject(
            value: _copyFence,
            name: "copy fence");
    }

    private void InitializeCopyFrame(
        Nv12Frame frame)
    {
        var allocator = nint.Zero;
        var allocatorId = GraphicsDevice.AllocatorId;

        var createAllocator =
            (delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)GraphicsDevice.Slot(
                value: _device,
                index: 9);

        var resultCode = createAllocator(
            _device,
            3,
            &allocatorId,
            &allocator);

        frame.CopyAllocator = allocator;

        GraphicsDevice.CheckHostResult(
            resultCode: resultCode,
            operation: "R49 copy allocator");

        GraphicsDevice.RequireHostObject(
            value: frame.CopyAllocator,
            name: "copy allocator");

        var list = nint.Zero;
        var listId = GraphicsDevice.HostListId;

        var createList =
            (delegate* unmanaged[Stdcall]<nint, uint, uint, nint, nint, Guid*, nint*, int>)GraphicsDevice.Slot(
                value: _device,
                index: 12);

        resultCode = createList(
            _device,
            0,
            3,
            frame.CopyAllocator,
            0,
            &listId,
            &list);

        frame.CopyList = list;

        GraphicsDevice.CheckHostResult(
            resultCode: resultCode,
            operation: "R49 copy list");

        GraphicsDevice.RequireHostObject(
            value: frame.CopyList,
            name: "copy list");

        GraphicsDevice.CheckHostResult(
            resultCode: ((delegate* unmanaged[Stdcall]<nint, int>)GraphicsDevice.Slot(
                value: frame.CopyList,
                index: 9))(frame.CopyList),
            operation: "R49 initial copy close");
    }

    private void RecordPlaneCopies(
        Nv12Frame frame,
        ID3D12GraphicsCommandList* commands)
    {
        for (var plane = 0; plane < 2; plane++)
        {
            var source = new TextureCopyLocation { Resource = frame.Upload, Type = 1, Footprint = _planes[plane] };
            var destination = new TextureCopyLocation { Resource = frame.Texture, Subresource = (uint)plane };

            commands->CopyTextureRegion(
                pDst: (D3D12_TEXTURE_COPY_LOCATION*)&destination,
                DstX: 0,
                DstY: 0,
                DstZ: 0,
                pSrc: (D3D12_TEXTURE_COPY_LOCATION*)&source,
                pSrcBox: null);
        }
    }

    private void RecordCopyFrame(
        Nv12Frame frame)
    {
        var commands = (ID3D12GraphicsCommandList*)frame.CopyList;

        GraphicsDevice.CheckHostResult(
            resultCode: ((ID3D12CommandAllocator*)frame.CopyAllocator)->Reset(),
            operation: "R49 copy allocator reset");

        GraphicsDevice.CheckHostResult(
            resultCode: commands->Reset(
                pAllocator: (ID3D12CommandAllocator*)frame.CopyAllocator,
                pInitialState: null),
            operation: "R49 copy list reset");

        // COMMON -> COPY_DEST implicit promotion; COPY execution decays to COMMON.
        RecordPlaneCopies(
            frame: frame,
            commands: commands);

        GraphicsDevice.CheckHostResult(
            resultCode: commands->Close(),
            operation: "R49 copy close");
    }

    private void SubmitCopyFrame(
        Nv12Frame frame,
        ulong value)
    {
        // Both lists have been closed successfully before either is submitted.
        // If a post-submit synchronization fails, returning would allow unsafe reuse.
        try
        {
            var list = frame.CopyList;

            var execute = (delegate* unmanaged[Stdcall]<nint, uint, nint*, void>)GraphicsDevice.Slot(
                value: _copyQueue,
                index: 10);

            var signal = (delegate* unmanaged[Stdcall]<nint, nint, ulong, int>)GraphicsDevice.Slot(
                value: _copyQueue,
                index: 14);

            var wait = (delegate* unmanaged[Stdcall]<nint, nint, ulong, int>)GraphicsDevice.Slot(
                value: _queue,
                index: 15);

            execute(
                _copyQueue,
                1,
                &list);

            GraphicsDevice.CheckHostResult(
                resultCode: signal(
                    _copyQueue,
                    _copyFence,
                    value),
                operation: "R49 copy signal");

            _copySubmissions++;

            _copyBytes += (ulong)_width * (ulong)_height * 3 / 2;

            // GPU-side wait: the CPU does not block for the copy fence.
            GraphicsDevice.CheckHostResult(
                resultCode: wait(
                    _queue,
                    _copyFence,
                    value),
                operation: "R49 direct queue wait");

            _copyWaits++;
        }
        catch (Exception exception)
        {
            Environment.FailFast(
                message: "R49 copy submission could not establish safe queue ordering.",
                exception: exception);
        }
    }

    private void CreateSwapChain(
        nint window)
    {
        var factory = nint.Zero;
        var baseChain = nint.Zero;
        var chain = nint.Zero;

        try
        {
            var factoryId = GraphicsDevice.FactoryId;

            GraphicsDevice.CheckHostResult(
                resultCode: GraphicsDevice.CreateDxgiFactory(
                    flags: 0,
                    iid: &factoryId,
                    factory: &factory),
                operation: "R43 DXGI factory");

            GraphicsDevice.RequireHostObject(
                value: factory,
                name: "DXGI factory");

            var description = new SwapDescription
            {
                Width = (uint)_width,
                Height = (uint)_height,
                Format = 87,
                SampleCount = 1,
                BufferUsage = 0x20,
                BufferCount = BufferCount,
                Scaling = 0,
                SwapEffect = 4,
                AlphaMode = 3
            };

            var create =
                (delegate* unmanaged[Stdcall]<nint, nint, nint, SwapDescription*, void*, nint, nint*, int>)
                GraphicsDevice.Slot(
                    value: factory,
                    index: 15);

            GraphicsDevice.CheckHostResult(
                resultCode: create(
                    factory,
                    _queue,
                    window,
                    &description,
                    null,
                    0,
                    &baseChain),
                operation: "R43 SwapChain");

            GraphicsDevice.RequireHostObject(
                value: baseChain,
                name: "SwapChain");

            var id = GraphicsDevice.SwapChainId;

            var query = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)GraphicsDevice.Slot(
                value: baseChain,
                index: 0);

            var resultCode = query(
                baseChain,
                &id,
                &chain);

            _chain = chain;

            GraphicsDevice.CheckHostResult(
                resultCode: resultCode,
                operation: "R43 IDXGISwapChain3");

            GraphicsDevice.RequireHostObject(
                value: _chain,
                name: "IDXGISwapChain3");
        }
        finally
        {
            GraphicsDevice.ReleaseHostObject(value: baseChain);
            GraphicsDevice.ReleaseHostObject(value: factory);
        }
    }

    private void InitializeFrame(
        Nv12Frame frame,
        uint index,
        ResourceDescription description)
    {
        frame.Texture = GraphicsDevice.CreateHostTransferResource(
            device: _device,
            description: description,
            kind: 1,
            state: _copyQueue == 0
                ? GraphicsDevice.CopyDestination
                : 0);

        if (_copyQueue != 0)
        {
            InitializeCopyFrame(frame: frame);
        }

        frame.Upload = GraphicsDevice.CreateHostTransferResource(
            device: _device,
            description: GraphicsDevice.HostBufferDescription(bytes: (ulong)_uploadBytes),
            kind: 2,
            state: GraphicsDevice.GenericRead);

        // Upload heaps may remain mapped for their entire lifetime. Each slot
        // is written only after its previous GPU submission has completed.
        var range = default(HostRange);
        var mapped = (void*)null;

        var map =
            (delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)GraphicsDevice.Slot(
                value: frame.Upload,
                index: 8);

        GraphicsDevice.CheckHostResult(
            resultCode: map(
                frame.Upload,
                0,
                &range,
                &mapped),
            operation: "R46 persistent upload map");

        frame.UploadMapped = true;

        frame.UploadAddress = (nint)mapped!;

        if (mapped == null)
        {
            throw new InvalidOperationException(message: "R46 upload map returned null.");
        }

        new Span<byte>(
            pointer: mapped,
            length: _uploadBytes).Clear();

        var outputDescription = GraphicsDevice.HostBufferDescription(bytes: _colorBytes);

        outputDescription.Flags = 4;

        frame.Output = GraphicsDevice.CreateHostTransferResource(
            device: _device,
            description: outputDescription,
            kind: 1,
            state: 8);

        var resourceId = GraphicsDevice.ResourceId;
        var buffer = nint.Zero;

        var getBuffer = (delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)GraphicsDevice.Slot(
            value: _chain,
            index: 9);

        var resultCode = getBuffer(
            _chain,
            index,
            &resourceId,
            &buffer);

        frame.Buffer = buffer;

        GraphicsDevice.CheckHostResult(
            resultCode: resultCode,
            operation: "R43 back buffer");

        GraphicsDevice.RequireHostObject(
            value: frame.Buffer,
            name: "back buffer");

        var heapDescription = new DescriptorHeapDescription { Kind = 0, Count = 2, Flags = 1 };
        var heapId = GraphicsDevice.DescriptorHeapId;
        var heap = nint.Zero;

        var createHeap =
            (delegate* unmanaged[Stdcall]<nint, DescriptorHeapDescription*, Guid*, nint*, int>)GraphicsDevice.Slot(
                value: _device,
                index: 14);

        resultCode = createHeap(
            _device,
            &heapDescription,
            &heapId,
            &heap);

        frame.Heap = heap;

        GraphicsDevice.CheckHostResult(
            resultCode: resultCode,
            operation: "R43 SRV heap");

        GraphicsDevice.RequireHostObject(
            value: frame.Heap,
            name: "SRV heap");

        var nativeDevice = (ID3D12Device*)_device;
        var nativeHeap = (ID3D12DescriptorHeap*)frame.Heap;
        var cpu = nativeHeap->GetCPUDescriptorHandleForHeapStart();
        var gpu = nativeHeap->GetGPUDescriptorHandleForHeapStart();
        var increment = nativeDevice->GetDescriptorHandleIncrementSize(DescriptorHeapType: 0);

        if (cpu.ptr == 0 || gpu.ptr == 0 || increment == 0)
        {
            throw new InvalidOperationException(message: "R43 invalid descriptor handles.");
        }

        var yView = new VideoPlaneView { Format = 61, Dimension = 4, Mapping = 5768, MipLevels = 1 };
        var uvView = new VideoPlaneView { Format = 49, Dimension = 4, Mapping = 5768, MipLevels = 1, PlaneSlice = 1 };

        nativeDevice->CreateShaderResourceView(
            pResource: (ID3D12Resource*)frame.Texture,
            pDesc: (D3D12_SHADER_RESOURCE_VIEW_DESC*)&yView,
            DestDescriptor: cpu);

        cpu.ptr += increment;

        nativeDevice->CreateShaderResourceView(
            pResource: (ID3D12Resource*)frame.Texture,
            pDesc: (D3D12_SHADER_RESOURCE_VIEW_DESC*)&uvView,
            DestDescriptor: cpu);

        var allocator = nint.Zero;
        var allocatorId = GraphicsDevice.AllocatorId;

        var createAllocator =
            (delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)GraphicsDevice.Slot(
                value: _device,
                index: 9);

        resultCode = createAllocator(
            _device,
            0,
            &allocatorId,
            &allocator);

        frame.Allocator = allocator;

        GraphicsDevice.CheckHostResult(
            resultCode: resultCode,
            operation: "R43 allocator");

        GraphicsDevice.RequireHostObject(
            value: frame.Allocator,
            name: "allocator");

        var list = nint.Zero;
        var listId = GraphicsDevice.HostListId;

        var createList =
            (delegate* unmanaged[Stdcall]<nint, uint, uint, nint, nint, Guid*, nint*, int>)GraphicsDevice.Slot(
                value: _device,
                index: 12);

        resultCode = createList(
            _device,
            0,
            0,
            frame.Allocator,
            0,
            &listId,
            &list);

        frame.List = list;

        GraphicsDevice.CheckHostResult(
            resultCode: resultCode,
            operation: "R43 list");

        GraphicsDevice.RequireHostObject(
            value: frame.List,
            name: "list");

        GraphicsDevice.CheckHostResult(
            resultCode: ((delegate* unmanaged[Stdcall]<nint, int>)GraphicsDevice.Slot(
                value: frame.List,
                index: 9))(frame.List),
            operation: "R43 initial close");
    }

    /// <summary>Submit one packed NV12 frame. True means DXGI accepted a non-occluded present.</summary>
    public bool Present(
        ReadOnlySpan<byte> nv12)
    {
        CheckThread();

        ObjectDisposedException.ThrowIf(
            condition: _disposed,
            instance: this);

        var yBytes = checked(_width * _height);

        if (nv12.Length != yBytes + yBytes / 2)
        {
            throw new ArgumentException(
                message: "Unexpected NV12 frame size.",
                paramName: nameof(nv12));
        }

        var started = Stopwatch.GetTimestamp();

        var index = ((delegate* unmanaged[Stdcall]<nint, uint>)GraphicsDevice.Slot(
            value: _chain,
            index: 36))(_chain);

        if (index >= BufferCount)
        {
            throw new InvalidOperationException(message: "R43 invalid back-buffer index.");
        }

        var frame = _frames[index];

        Wait(value: frame.FenceValue);

        var chromaRows = _height / 2;

        var luma = nv12[..yBytes];
        var chroma = nv12[yBytes..];

        // The initial mapping cleared all padding. Subsequent writes touch
        // only active pixels, never reading write-combined upload memory.
        var upload = new Span<byte>(
            pointer: (void*)frame.UploadAddress,
            length: _uploadBytes);

        GraphicsDevice.CopyVideoRows(
            source: luma,
            stride: _width,
            destination: upload,
            layout: _planes[0],
            width: _width,
            rows: _height);

        GraphicsDevice.CopyVideoRows(
            source: chroma,
            stride: _width,
            destination: upload,
            layout: _planes[1],
            width: _width,
            rows: chromaRows);

        var commands = (ID3D12GraphicsCommandList*)frame.List;

        GraphicsDevice.CheckHostResult(
            resultCode: ((ID3D12CommandAllocator*)frame.Allocator)->Reset(),
            operation: "R43 allocator reset");

        GraphicsDevice.CheckHostResult(
            resultCode: commands->Reset(
                pAllocator: (ID3D12CommandAllocator*)frame.Allocator,
                pInitialState: null),
            operation: "R43 command reset");

        if (_copyQueue == 0)
        {
            RecordPlaneCopies(
                frame: frame,
                commands: commands);
        }
        else
        {
            RecordCopyFrame(frame: frame);
        }

        GraphicsDevice.TransitionHostResource(
            list: frame.List,
            resource: frame.Texture,
            before: _copyQueue == 0
                ? GraphicsDevice.CopyDestination
                : 0,
            after: 0x40);

        var heap = (ID3D12DescriptorHeap*)frame.Heap;

        commands->SetDescriptorHeaps(
            NumDescriptorHeaps: 1,
            ppDescriptorHeaps: &heap);

        commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)_pipeline);
        commands->SetComputeRootSignature(pRootSignature: (ID3D12RootSignature*)_root);

        commands->SetComputeRootDescriptorTable(
            RootParameterIndex: 0,
            BaseDescriptor: heap->GetGPUDescriptorHandleForHeapStart());

        var address = ((ID3D12Resource*)frame.Output)->GetGPUVirtualAddress();

        if (address == 0 || (address & 3UL) != 0)
        {
            throw new InvalidOperationException(message: "R43 invalid UAV address.");
        }

        commands->SetComputeRootUnorderedAccessView(
            RootParameterIndex: 1,
            BufferLocation: address);

        commands->Dispatch(
            ThreadGroupCountX: (uint)((_width + 7) / 8),
            ThreadGroupCountY: (uint)((_height + 7) / 8),
            ThreadGroupCountZ: 1);

        GraphicsDevice.TransitionHostResource(
            list: frame.List,
            resource: frame.Output,
            before: 8,
            after: GraphicsDevice.CopySource);

        GraphicsDevice.TransitionHostResource(
            list: frame.List,
            resource: frame.Buffer,
            before: 0,
            after: GraphicsDevice.CopyDestination);

        var output = new TextureCopyLocation { Resource = frame.Output, Type = 1, Footprint = _colorLayout };
        var target = new TextureCopyLocation { Resource = frame.Buffer };

        commands->CopyTextureRegion(
            pDst: (D3D12_TEXTURE_COPY_LOCATION*)&target,
            DstX: 0,
            DstY: 0,
            DstZ: 0,
            pSrc: (D3D12_TEXTURE_COPY_LOCATION*)&output,
            pSrcBox: null);

        GraphicsDevice.TransitionHostResource(
            list: frame.List,
            resource: frame.Buffer,
            before: GraphicsDevice.CopyDestination,
            after: 0);

        GraphicsDevice.TransitionHostResource(
            list: frame.List,
            resource: frame.Output,
            before: GraphicsDevice.CopySource,
            after: 8);

        GraphicsDevice.TransitionHostResource(
            list: frame.List,
            resource: frame.Texture,
            before: 0x40,
            after: _copyQueue == 0
                ? GraphicsDevice.CopyDestination
                : 0);

        GraphicsDevice.CheckHostResult(
            resultCode: commands->Close(),
            operation: "R43 close");

        if (_nextFence >= ulong.MaxValue - 1)
        {
            throw new InvalidOperationException(message: "R43 fence timeline exhausted.");
        }

        var list = frame.List;
        var value = _nextFence + 1;

        var execute = (delegate* unmanaged[Stdcall]<nint, uint, nint*, void>)GraphicsDevice.Slot(
            value: _queue,
            index: 10);

        var present = (delegate* unmanaged[Stdcall]<nint, uint, uint, int>)GraphicsDevice.Slot(
            value: _chain,
            index: 8);

        var signal = (delegate* unmanaged[Stdcall]<nint, nint, ulong, int>)GraphicsDevice.Slot(
            value: _queue,
            index: 14);

        if (_copyQueue != 0)
        {
            SubmitCopyFrame(
                frame: frame,
                value: value);
        }

        execute(
            _queue,
            1,
            &list);

        var result = 0;

        try
        {
            result = present(
                _chain,
                1,
                0);
        }
        finally
        {
            // No allocator, upload heap or descriptor can be reused until this signal completes.
            var resultCode = signal(
                _queue,
                _fence,
                value);

            if (resultCode < 0)
            {
                Environment.FailFast(message: $"R43 signal failed after submission: 0x{resultCode:X8}.");
            }

            _nextFence = value;

            frame.FenceValue = value;

            _submitted++;
        }

        GraphicsDevice.CheckHostResult(
            resultCode: result,
            operation: "R43 present");

        _submitTicks += Stopwatch.GetTimestamp() - started;

        if (result != 0)
        {
            return false;
        }

        _presented++;

        return true;
    }

    private void Wait(
        ulong value)
    {
        if (value == 0)
        {
            return;
        }

        // Any failure to prove completion is fatal; never release live GPU objects on timeout.
        try
        {
            var getCompleted = (delegate* unmanaged[Stdcall]<nint, ulong>)GraphicsDevice.Slot(
                value: _fence,
                index: 8);

            var completed = getCompleted(_fence);

            if (completed == ulong.MaxValue)
            {
                Environment.FailFast(message: "R43 device removed.");
            }

            if (completed >= value)
            {
                return;
            }

            var start = Stopwatch.GetTimestamp();

            _completion.Reset();

            var setEvent = (delegate* unmanaged[Stdcall]<nint, ulong, nint, int>)GraphicsDevice.Slot(
                value: _fence,
                index: 9);

            var resultCode = setEvent(
                _fence,
                value,
                _completion.SafeWaitHandle.DangerousGetHandle());

            if (resultCode < 0 || !_completion.WaitOne(timeout: TimeSpan.FromSeconds(seconds: 15)))
            {
                Environment.FailFast(message: $"R43 completion wait failed: 0x{resultCode:X8}.");
            }

            completed = getCompleted(_fence);

            if (completed == ulong.MaxValue || completed < value)
            {
                Environment.FailFast(message: "R43 invalid GPU completion.");
            }

            _waitCount++;

            _waitTicks += Stopwatch.GetTimestamp() - start;
        }
        catch (Exception exception)
        {
            Environment.FailFast(
                message: "R43 completion could not be proved.",
                exception: exception);
        }
    }

    private void CheckThread()
    {
        if (Environment.CurrentManagedThreadId != _owner)
        {
            throw new InvalidOperationException(message: "R43 presenter is thread-affine.");
        }
    }

    private void ReleaseObjects()
    {
        foreach (var frame in _frames)
        {
            GraphicsDevice.ReleaseHostObject(value: frame.CopyList);
            GraphicsDevice.ReleaseHostObject(value: frame.CopyAllocator);
            GraphicsDevice.ReleaseHostObject(value: frame.List);
            GraphicsDevice.ReleaseHostObject(value: frame.Allocator);
            GraphicsDevice.ReleaseHostObject(value: frame.Heap);
            GraphicsDevice.ReleaseHostObject(value: frame.Buffer);
            GraphicsDevice.ReleaseHostObject(value: frame.Output);

            if (frame.UploadMapped)
            {
                var range = new HostRange { End = (nuint)_uploadBytes };

                var unmap =
                    (delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)GraphicsDevice.Slot(
                        value: frame.Upload,
                        index: 9);

                unmap(
                    frame.Upload,
                    0,
                    &range);

                frame.UploadMapped = false;

                frame.UploadAddress = 0;
            }

            GraphicsDevice.ReleaseHostObject(value: frame.Upload);
            GraphicsDevice.ReleaseHostObject(value: frame.Texture);
        }

        GraphicsDevice.ReleaseHostObject(value: _chain);
        GraphicsDevice.ReleaseHostObject(value: _pipeline);
        GraphicsDevice.ReleaseHostObject(value: _root);
        GraphicsDevice.ReleaseHostObject(value: _copyFence);
        GraphicsDevice.ReleaseHostObject(value: _copyQueue);
        GraphicsDevice.ReleaseHostObject(value: _fence);
        GraphicsDevice.ReleaseHostObject(value: _queue);
        GraphicsDevice.ReleaseHostObject(value: _device);
    }
}
