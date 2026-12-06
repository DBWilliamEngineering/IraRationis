// /*
//  * @file SwapChainPresenter.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Presentation\SwapChainPresenter.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Presentation.Models;
using GraphicsDevice = IraRationis.Graphics.ConsoleGraphicsDevice.ConsoleGraphicsDevice;

namespace IraRationis.Graphics.Presentation;

internal sealed unsafe class SwapChainPresenter
{
    private readonly nint _chain;

    private readonly EventWaitHandle _event = new(
        initialState: false,
        mode: EventResetMode.AutoReset);

    private readonly nint _fence;

    private readonly SwapChainFrameSlot[] _slots = [new(), new(), new()];

    private ulong _nextValue;

    private bool _poisoned;

    private uint _width, _height, _format;

    public SwapChainPresenter(
        nint window,
        nint queue,
        uint width,
        uint height,
        uint format)
    {
        Window = window;

        Queue = queue;

        _width = width;

        _height = height;

        _format = format;

        _ = ((delegate* unmanaged[Stdcall]<nint, uint>)GraphicsDevice.Slot(
            value: queue,
            index: 1))(queue);

        nint factory = 0, baseChain = 0, chain = 0, fence = 0;

        try
        {
            var factoryId = GraphicsDevice.FactoryId;

            GraphicsDevice.CheckHostResult(
                resultCode: GraphicsDevice.CreateDxgiFactory(
                    flags: 0,
                    iid: &factoryId,
                    factory: &factory),
                operation: "R19 CreateDXGIFactory2");

            var desc = new SwapDescription
            {
                Width = width,
                Height = height,
                Format = format,
                SampleCount = 1,
                BufferUsage = 0x20,
                BufferCount = GraphicsDevice.SwapChainBufferCount,
                Scaling = 0,
                SwapEffect = 4,
                AlphaMode = 3
            };

            GraphicsDevice.CheckHostResult(
                resultCode: ((delegate* unmanaged[Stdcall]<nint, nint, nint, SwapDescription*, void*, nint, nint*, int>)
                    GraphicsDevice.Slot(
                        value: factory,
                        index: 15))(
                    factory,
                    queue,
                    window,
                    &desc,
                    null,
                    0,
                    &baseChain),
                operation: "R19 CreateSwapChainForHwnd");

            var chainId = GraphicsDevice.SwapChainId;

            GraphicsDevice.CheckHostResult(
                resultCode: ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)GraphicsDevice.Slot(
                    value: baseChain,
                    index: 0))(
                    baseChain,
                    &chainId,
                    &chain),
                operation: "R19 IDXGISwapChain3");

            _chain = chain;

            var fenceId = GraphicsDevice.FenceId;
            var device = (nint)GraphicsDevice._host;

            GraphicsDevice.CheckHostResult(
                resultCode: ((delegate* unmanaged[Stdcall]<nint, ulong, uint, Guid*, nint*, int>)GraphicsDevice.Slot(
                    value: device,
                    index: 36))(
                    device,
                    0,
                    0,
                    &fenceId,
                    &fence),
                operation: "R19 frame fence");

            _fence = fence;

            for (var index = 0; index < _slots.Length; index++)
            {
                var slot = _slots[index];
                var resourceId = GraphicsDevice.ResourceId;

                nint buffer = 0;

                GraphicsDevice.CheckHostResult(
                    resultCode: ((delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)GraphicsDevice.Slot(
                        value: _chain,
                        index: 9))(
                        _chain,
                        (uint)index,
                        &resourceId,
                        &buffer),
                    operation: "R19 GetBuffer");

                slot.Buffer = buffer;

                GraphicsDevice.CreateUtilityCommandList(
                    allocator: out slot.Allocator,
                    list: out slot.List);

                GraphicsDevice.CheckHostResult(
                    resultCode: ((delegate* unmanaged[Stdcall]<nint, int>)GraphicsDevice.Slot(
                        value: slot.List,
                        index: 9))(slot.List),
                    operation: "R19 initial close");
            }
        }
        catch
        {
            // No command list has been submitted during construction.
            foreach (var slot in _slots)
            {
                GraphicsDevice.ReleaseUtilityCommands(
                    list: slot.List,
                    allocator: slot.Allocator,
                    resource: slot.Buffer);
            }

            if (_fence != 0)
            {
                _ = GraphicsDevice.HostRelease(value: _fence);
            }

            if (_chain != 0)
            {
                _ = GraphicsDevice.HostRelease(value: _chain);
            }

            _ = GraphicsDevice.HostRelease(value: queue);

            _event.Dispose();

            throw;
        }
        finally
        {
            if (baseChain != 0)
            {
                _ = GraphicsDevice.HostRelease(value: baseChain);
            }

            if (factory != 0)
            {
                _ = GraphicsDevice.HostRelease(value: factory);
            }
        }
    }

    public nint Window
    {
        get;
    }

    public nint Queue
    {
        get;
    }

    public bool Matches(
        uint width,
        uint height,
        uint format)
    {
        return width == _width && height == _height && format == _format;
    }

    // Called only under the presentation gate, on the original queue/window.
    // No scaling or reinterpretation of the guest source is implied.
    public void Resize(
        uint width,
        uint height,
        uint format)
    {
        if (_poisoned)
        {
            throw new InvalidOperationException(message: "Cannot resize a poisoned presenter.");
        }

        if (Matches(
                width: width,
                height: height,
                format: format))
        {
            return;
        }

        var retired = false;

        try
        {
            // Retire every source and back-buffer use before releasing any buffer.
            foreach (var slot in _slots)
            {
                WaitForSlot(slot: slot);
            }

            retired = true;

            foreach (var slot in _slots)
            {
                // Destroy recorded list/allocator references as well as GetBuffer references.
                GraphicsDevice.ReleaseUtilityCommands(
                    list: slot.List,
                    allocator: slot.Allocator,
                    resource: slot.Buffer);

                slot.List = 0;
                slot.Allocator = 0;
                slot.Buffer = 0;
            }

            // IDXGISwapChain::ResizeBuffers (slot 13). This chain was created without flags.
            GraphicsDevice.CheckHostResult(
                resultCode: ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, uint, uint, int>)
                    GraphicsDevice.Slot(
                        value: _chain,
                        index: 13))(
                    _chain,
                    (uint)_slots.Length,
                    width,
                    height,
                    format,
                    0),
                operation: "resize presentation buffers");

            for (var index = 0; index < _slots.Length; index++)
            {
                var slot = _slots[index];
                var resourceId = GraphicsDevice.ResourceId;
                nint buffer = 0;

                GraphicsDevice.CheckHostResult(
                    resultCode: ((delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)GraphicsDevice.Slot(
                        value: _chain,
                        index: 9))(
                        _chain,
                        (uint)index,
                        &resourceId,
                        &buffer),
                    operation: "resized presentation buffer");

                slot.Buffer = buffer;

                GraphicsDevice.CreateUtilityCommandList(
                    allocator: out slot.Allocator,
                    list: out slot.List);

                GraphicsDevice.CheckHostResult(
                    resultCode: ((delegate* unmanaged[Stdcall]<nint, int>)GraphicsDevice.Slot(
                        value: slot.List,
                        index: 9))(slot.List),
                    operation: "resized presentation list close");
            }

            _width = width;
            _height = height;
            _format = format;
        }
        catch
        {
            // No further copy or reset may use a partially rebuilt chain.
            // If the fence wait itself failed, leave in-flight objects untouched.
            _poisoned = true;

            if (retired)
            {
                foreach (var slot in _slots)
                {
                    GraphicsDevice.ReleaseUtilityCommands(
                        list: slot.List,
                        allocator: slot.Allocator,
                        resource: slot.Buffer);

                    slot.List = 0;
                    slot.Allocator = 0;
                    slot.Buffer = 0;
                }
            }

            throw;
        }
    }

    private void WaitForSlot(
        SwapChainFrameSlot slot)
    {
        if (slot.FenceValue == 0)
        {
            return;
        }

        var completed = ((delegate* unmanaged[Stdcall]<nint, ulong>)GraphicsDevice.Slot(
            value: _fence,
            index: 8))(_fence);

        if (completed == ulong.MaxValue)
        {
            throw new InvalidOperationException(message: "R19 GPU removed");
        }

        if (completed < slot.FenceValue)
        {
            GraphicsDevice.CheckHostResult(
                resultCode: ((delegate* unmanaged[Stdcall]<nint, ulong, nint, int>)GraphicsDevice.Slot(
                    value: _fence,
                    index: 9))(
                    _fence,
                    slot.FenceValue,
                    _event.SafeWaitHandle.DangerousGetHandle()),
                operation: "R19 frame fence event");

            if (!_event.WaitOne(millisecondsTimeout: GraphicsDevice.MemoryWaitTimeoutMilliseconds))
            {
                throw new InvalidOperationException(message: "R19 frame fence timed out");
            }

            completed = ((delegate* unmanaged[Stdcall]<nint, ulong>)GraphicsDevice.Slot(
                value: _fence,
                index: 8))(_fence);

            if (completed == ulong.MaxValue || completed < slot.FenceValue)
            {
                throw new InvalidOperationException(message: "R19 frame fence completion invalid");
            }
        }

        if (slot.Source != 0)
        {
            _ = GraphicsDevice.HostRelease(value: slot.Source);

            slot.Source = 0;
        }

        slot.FenceValue = 0;
    }

    public int Present(
        nint source)
    {
        if (_poisoned)
        {
            return GraphicsDevice.NotImplemented;
        }

        try
        {
            var index = ((delegate* unmanaged[Stdcall]<nint, uint>)GraphicsDevice.Slot(
                value: _chain,
                index: 36))(_chain);

            if (index >= _slots.Length)
            {
                throw new InvalidOperationException(message: "R19 invalid swap-chain buffer index");
            }

            var slot = _slots[index];

            WaitForSlot(slot: slot);

            GraphicsDevice.CheckHostResult(
                resultCode: ((delegate* unmanaged[Stdcall]<nint, int>)GraphicsDevice.Slot(
                    value: slot.Allocator,
                    index: 8))(slot.Allocator),
                operation: "R19 allocator reset");

            GraphicsDevice.CheckHostResult(
                resultCode: ((delegate* unmanaged[Stdcall]<nint, nint, nint, int>)GraphicsDevice.Slot(
                    value: slot.List,
                    index: 10))(
                    slot.List,
                    slot.Allocator,
                    0),
                operation: "R19 list reset");

            // Guest draw paths currently restore COMMON. PRESENT is also 0.
            GraphicsDevice.TransitionHostResource(
                list: slot.List,
                resource: source,
                before: 0,
                after: GraphicsDevice.CopySource);

            GraphicsDevice.TransitionHostResource(
                list: slot.List,
                resource: slot.Buffer,
                before: 0,
                after: GraphicsDevice.CopyDestination);

            ((delegate* unmanaged[Stdcall]<nint, nint, nint, void>)GraphicsDevice.Slot(
                value: slot.List,
                index: 17))(
                slot.List,
                slot.Buffer,
                source);

            GraphicsDevice.TransitionHostResource(
                list: slot.List,
                resource: slot.Buffer,
                before: GraphicsDevice.CopyDestination,
                after: 0);

            GraphicsDevice.TransitionHostResource(
                list: slot.List,
                resource: source,
                before: GraphicsDevice.CopySource,
                after: 0);

            GraphicsDevice.CheckHostResult(
                resultCode: ((delegate* unmanaged[Stdcall]<nint, int>)GraphicsDevice.Slot(
                    value: slot.List,
                    index: 9))(slot.List),
                operation: "R19 list close");

            // Keep the source alive until the copy completes, even if the
            // guest releases its resource immediately after PresentX.
            _ = ((delegate* unmanaged[Stdcall]<nint, uint>)GraphicsDevice.Slot(
                value: source,
                index: 1))(source);

            slot.Source = source;

            var list = slot.List;

            ((delegate* unmanaged[Stdcall]<nint, uint, nint*, void>)GraphicsDevice.Slot(
                value: Queue,
                index: 10))(
                Queue,
                1,
                &list);

            var resultCode =
                ((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)GraphicsDevice.Slot(
                    value: _chain,
                    index: 8))(
                    _chain,
                    1,
                    0);

            var value = ++_nextValue;

            GraphicsDevice.CheckHostResult(
                resultCode: ((delegate* unmanaged[Stdcall]<nint, nint, ulong, int>)GraphicsDevice.Slot(
                    value: Queue,
                    index: 14))(
                    Queue,
                    _fence,
                    value),
                operation: "R19 frame fence signal");

            slot.FenceValue = value;

            return resultCode;
        }
        catch
        {
            // A submission may be in flight. Do not reset/release unknown
            // resources or reuse this presenter after a synchronization error.
            _poisoned = true;

            throw;
        }
    }
}
