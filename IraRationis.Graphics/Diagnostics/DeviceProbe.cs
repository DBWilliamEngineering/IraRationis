// /*
//  * @file DeviceProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Diagnostics\DeviceProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Diagnostics.Models;
using IraRationis.Graphics.Textures;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Raster;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using GraphicsDevice = IraRationis.Graphics.ConsoleGraphicsDevice.ConsoleGraphicsDevice;

namespace IraRationis.Graphics.Diagnostics;

public static unsafe class DeviceProbe
{
    public static int Execute(
        TextWriter writer)
    {
        NativeShaderProbe.Verify();

        writer.WriteLine(value: "Native shader extraction and scalar diagnostic lowering passed (CPU only).");

        PlanarColorShaderCompiler.VerifyAuthoredContracts();

        writer.WriteLine(value: "Planar color shader and resource contracts passed (CPU only).");

        TextureComputerProbe.Verify();

        writer.WriteLine(value: "XG texture computer ABI and layout tests passed.");

        GraphicsDevice.VerifyAbiInitialization();

        writer.WriteLine(value: "ABI initialization, null-table diagnostics and root signature registration passed.");

        GraphicsDevice.VerifyColorTransformHostCompilation(writer: writer);

        var create = (delegate* unmanaged[Stdcall]<nint, uint*, Guid*, nint*, int>)GraphicsDevice.ExportAddress;
        var version = 0x00020004U;
        var deviceId = new Guid(g: "189819f1-1db6-4b57-be54-1821339b85f7");
        var device11Id = new Guid(g: "5405c344-d457-444e-b4dd-2366e45aee39");
        var queueId = new Guid(g: "0ec870a6-5d7e-4c22-8cfc-5baae07616ed");
        var fenceId = new Guid(g: "0a753dcf-c4d8-4b91-adf6-be5a60d95a76");
        var allocatorId = new Guid(g: "6102dee4-af59-4b09-b999-b44d73f09b24");
        var device = (nint)0;
        var queue = (nint)0;
        var fence = (nint)0;
        var allocator = (nint)0;
        var list = (nint)0;
        var listId = new Guid(g: "c3827890-4024-474c-98cf-645b51dc4874");

        var listDesc = stackalloc uint[4];
        var heap = stackalloc uint[5];
        var blend = stackalloc float[4];

        try
        {
            foreach (var newer in new[] { false, true })
            {
                var id = newer
                    ? device11Id
                    : deviceId;

                Check(
                    result: create(
                        0,
                        &version,
                        &id,
                        &device),
                    operation: "Device creation");

                if (device == 0 || *((byte*)device + 0x18) == 0)
                {
                    throw new InvalidOperationException(message: "Console device layout check failed.");
                }

                var heapProperties = (delegate* unmanaged[Stdcall]<uint*, nint, uint, uint, uint*>)Slot(
                    value: device,
                    index: 26);

                if (heapProperties(
                        heap,
                        device,
                        0,
                        2)
                    != heap
                    || heap[0] != 4
                    || heap[1] != 3
                    || heap[2] != 1
                    || heap[3] != 1
                    || heap[4] != 1)
                {
                    throw new InvalidOperationException(message: "Console heap property ABI check failed.");
                }

                VerifyFrameAndDisplay(device: device);

                GraphicsDevice.VerifyResourceAbi(device: device);

                GraphicsDevice.VerifyDescriptorAbi(device: device);

                GraphicsDevice.VerifyRootSignatureAbi(device: device);

                GraphicsDevice.VerifyComputePipelineAbi(device: device);

                GraphicsDevice.VerifyQueryHeapAbi(device: device);

                GraphicsDevice.VerifyDeviceBatchAbi(device: device);

                writer.WriteLine(
                    value: "Query heap creation, description ownership and interface ABI passed (CPU only).");

                writer.WriteLine(value: "Compute pipeline ABI, shader deduplication and ownership passed (CPU only).");

                writer.WriteLine(value: "Root signature blob ownership and interface ABI passed.");

                writer.WriteLine(value: "Resource CPU backing, aliases, page pools and descriptor ABI passed.");

                var desc = new ProbeQueueDescription { Nodes = 1 };

                var createQueue =
                    (delegate* unmanaged[Stdcall]<nint, ProbeQueueDescription*, Guid*, nint*, int>)Slot(
                        value: device,
                        index: 8);

                Check(
                    result: createQueue(
                        device,
                        &desc,
                        &queueId,
                        &queue),
                    operation: "Queue creation");

                var queueDesc = default(ProbeQueueDescription);

                var describe =
                    (delegate* unmanaged[Stdcall]<nint, ProbeQueueDescription*, void>)Slot(
                        value: queue,
                        index: newer
                            ? 28
                            : 26);

                describe(
                    queue,
                    &queueDesc);

                if (queueDesc.Nodes != 1 || queueDesc.Kind != 0)
                {
                    throw new InvalidOperationException(message: "Console queue description ABI check failed.");
                }

                var createFence = (delegate* unmanaged[Stdcall]<nint, ulong, uint, Guid*, nint*, int>)Slot(
                    value: device,
                    index: 36);

                Check(
                    result: createFence(
                        device,
                        0,
                        0,
                        &fenceId,
                        &fence),
                    operation: "Fence creation");

                GraphicsDevice.VerifyFenceAddressHostProbe(
                    device: device,
                    queue: queue,
                    fence: fence);

                var createAllocator = (delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)Slot(
                    value: device,
                    index: 9);

                Check(
                    result: createAllocator(
                        device,
                        0,
                        &allocatorId,
                        &allocator),
                    operation: "Allocator creation");

                var reset = (delegate* unmanaged[Stdcall]<nint, int>)Slot(
                    value: allocator,
                    index: 8);

                Check(
                    result: reset(allocator),
                    operation: "Allocator reset");

                new Span<uint>(
                    pointer: listDesc,
                    length: 4).Clear();

                listDesc[2] = 1;

                var createList =
                    (delegate* unmanaged[Stdcall]<nint, uint*, nint, nint, Guid*, nint*, int>)Slot(
                        value: device,
                        index: 73);

                Check(
                    result: createList(
                        device,
                        listDesc,
                        allocator,
                        0,
                        &listId,
                        &list),
                    operation: "CreateCommandListX");

                if (*(ulong*)(list + 0x18) != 0 || *(ulong*)(list + 0x28) != 0)
                {
                    throw new InvalidOperationException(message: "Command list inline layout check failed.");
                }

                var viewport = new D3D12_VIEWPORT { Width = 1280, Height = 720, MaxDepth = 1 };
                var scissor = default(RECT);

                ((int*)&scissor)[2] = 1280;

                ((int*)&scissor)[3] = 720;

                new Span<float>(
                    pointer: blend,
                    length: 4).Fill(value: 1);

                ((delegate* unmanaged[Stdcall]<nint, uint, void>)Slot(
                    value: list,
                    index: 20))(
                    list,
                    4);

                ((delegate* unmanaged[Stdcall]<nint, uint, D3D12_VIEWPORT*, void>)Slot(
                    value: list,
                    index: 21))(
                    list,
                    1,
                    &viewport);

                ((delegate* unmanaged[Stdcall]<nint, uint, RECT*, void>)Slot(
                    value: list,
                    index: 22))(
                    list,
                    1,
                    &scissor);

                ((delegate* unmanaged[Stdcall]<nint, float*, void>)Slot(
                    value: list,
                    index: 23))(
                    list,
                    blend);

                ((delegate* unmanaged[Stdcall]<nint, uint, void>)Slot(
                    value: list,
                    index: 24))(
                    list,
                    0);

                var syncTop =
                    (delegate* unmanaged[Stdcall]<nint, uint, uint, ulong, ulong, void>)Slot(
                        value: list,
                        index: newer
                            ? 131
                            : 129);

                var syncBottom =
                    (delegate* unmanaged[Stdcall]<nint, uint, uint, ulong, ulong, void>)Slot(
                        value: list,
                        index: newer
                            ? 132
                            : 130);

                syncTop(
                    list,
                    0,
                    0,
                    0,
                    0);

                syncBottom(
                    list,
                    0,
                    0,
                    0,
                    0);

                GraphicsDevice.VerifyBarrierRecording(
                    list: list,
                    newer: newer);

                var clearReadback = GraphicsDevice.RecordHostClearProbe(
                    device: device,
                    list: list);

                // Captured guest pairing and its original typed default, both
                // using real materialization, descriptors, clears and readbacks.
                var linearReadback = GraphicsDevice.RecordHostClearProbe(
                    device: device,
                    list: list,
                    resourceFormat: 29,
                    viewFormat: 28,
                    red: 0.25f);

                var srgbReadback = GraphicsDevice.RecordHostClearProbe(
                    device: device,
                    list: list,
                    resourceFormat: 29,
                    viewFormat: 0,
                    red: 0.25f);

                ulong marker = 0;

                var write = (delegate* unmanaged[Stdcall]<nint, ulong, ulong, uint, uint, void>)Slot(
                    value: list,
                    index: newer
                        ? 72
                        : 70);

                var waitValue =
                    (delegate* unmanaged[Stdcall]<nint, ulong, uint, ulong, void>)Slot(
                        value: list,
                        index: newer
                            ? 74
                            : 72);

                write(
                    list,
                    (ulong)&marker,
                    0x1234,
                    0,
                    0);

                waitValue(
                    list,
                    (ulong)&marker,
                    3,
                    0x1234);

                GraphicsDevice.VerifyBarrierRecording(
                    list: list,
                    newer: newer);

                write(
                    list,
                    (ulong)&marker,
                    0x5678,
                    0,
                    0);

                var fenceAddress = ((delegate* unmanaged[Stdcall]<nint, ulong>)Slot(
                    value: fence,
                    index: 12))(fence);

                write(
                    list,
                    fenceAddress,
                    9,
                    0,
                    0);

                waitValue(
                    list,
                    fenceAddress,
                    3,
                    9);

                if (Volatile.Read(location: ref *(ulong*)(nuint)fenceAddress) != 0)
                {
                    throw new InvalidOperationException(message: "Fence packet write executed while recording.");
                }

                if (marker != 0)
                {
                    throw new InvalidOperationException(message: "A command memory write executed while recording.");
                }

                var close = (delegate* unmanaged[Stdcall]<nint, int>)Slot(
                    value: list,
                    index: 9);

                Check(
                    result: close(list),
                    operation: "Close command list");

                var execute = (delegate* unmanaged[Stdcall]<nint, uint, nint*, void>)Slot(
                    value: queue,
                    index: 10);

                execute(
                    queue,
                    1,
                    &list);

                GraphicsDevice.AwaitProbeQueueCompletion(queue: queue);

                if (Volatile.Read(location: ref marker) != 0x5678)
                {
                    throw new InvalidOperationException(message: "Segmented command write/wait order failed.");
                }

                writer.WriteLine(value: "[graphics-probe] GPU fence-ordered write/wait/write passed.");

                writer.WriteLine(
                    value:
                    $"[graphics-probe] {(newer ? "Legacy and enhanced" : "Legacy")} barrier recording and segmented submission passed (ordering only).");

                var signal = (delegate* unmanaged[Stdcall]<nint, nint, ulong, int>)Slot(
                    value: queue,
                    index: newer
                        ? 16
                        : 14);

                var complete = (delegate* unmanaged[Stdcall]<nint, ulong>)Slot(
                    value: fence,
                    index: 8);

                if (Volatile.Read(location: ref *(ulong*)(nuint)fenceAddress) != 9 || complete(fence) != 9)
                {
                    throw new InvalidOperationException(
                        message: "Fence packet write/wait did not update both completion domains.");
                }

                writer.WriteLine(value: "[graphics-probe] Segmented fence-address write/wait passed.");

                var setEvent = (delegate* unmanaged[Stdcall]<nint, ulong, nint, int>)Slot(
                    value: fence,
                    index: 9);

                using var completion = new EventWaitHandle(
                    initialState: false,
                    mode: EventResetMode.AutoReset);

                Check(
                    result: setEvent(
                        fence,
                        42,
                        completion.SafeWaitHandle.DangerousGetHandle()),
                    operation: "Fence event registration");

                Check(
                    result: signal(
                        queue,
                        fence,
                        42),
                    operation: "Queue signal");

                if (!completion.WaitOne(timeout: TimeSpan.FromSeconds(seconds: 10)) || complete(fence) != 42)
                {
                    Environment.FailFast(
                        message: "Graphics device probe: fence did not complete; objects may still be in flight.");
                }

                // A fence event can precede retirement of the scheduler's retained reference.
                GraphicsDevice.AwaitProbeQueueCompletion(queue: queue);

                GraphicsDevice.VerifyHostClearProbe(readback: clearReadback);

                GraphicsDevice.VerifyHostClearProbe(
                    readback: linearReadback,
                    expectedRed: 64,
                    tolerance: 1);

                GraphicsDevice.VerifyHostClearProbe(
                    readback: srgbReadback,
                    expectedRed: 137,
                    tolerance: 1);

                writer.WriteLine(
                    value:
                    "[graphics-probe] Guest sRGB backing with linear and default sRGB RTVs passed GPU readback.");

                GraphicsDevice.VerifyHostResourceAbi(
                    device: device,
                    queue: queue,
                    allocator: allocator);

                GraphicsDevice.VerifyNativeQueryExecution(
                    device: device,
                    queue: queue);

                GraphicsDevice.VerifyDepthlessVertexFetchGpu();
                GraphicsDevice.VerifyIndexedUiGpu(queue: queue);
                GraphicsDevice.VerifyEntityMaskClearDepthGpu(queue: queue);

                GraphicsDevice.VerifyDescriptorTables(guestQueue: queue);

                Check(
                    result: reset(allocator),
                    operation: "Allocator reset after completion");

                var resetList =
                    (delegate* unmanaged[Stdcall]<nint, nint, nint, uint, int>)Slot(
                        value: list,
                        index: newer
                            ? 139
                            : 137);

                Check(
                    result: resetList(
                        list,
                        allocator,
                        0,
                        0),
                    operation: "ResetCommandListX");

                Check(
                    result: close(list),
                    operation: "Close reset list");

                writer.WriteLine(
                    value:
                    $"Device ABI {(newer ? "newer" : "older")}: queue, allocator, frame clock, display enumeration, raster state, list synchronization, submission and fence passed.");

                Release(value: ref list);

                Release(value: ref allocator);

                Release(value: ref fence);

                GraphicsDevice.VerifyFenceAddressProbeCleanup();

                Release(value: ref queue);

                Release(value: ref device);
            }

            return 0;
        }
        finally
        {
            Release(value: ref list);

            Release(value: ref allocator);

            Release(value: ref fence);

            Release(value: ref queue);

            Release(value: ref device);

            // The managed device and its unmanaged tables have process lifetime.
        }
    }

    private static void VerifyFrameAndDisplay(
        nint device)
    {
        var interval = (delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, int>)Slot(
            value: device,
            index: 78);

        var schedule = (delegate* unmanaged[Stdcall]<nint, uint, uint, nint, uint, int>)Slot(
            value: device,
            index: 79);

        var wait = (delegate* unmanaged[Stdcall]<nint, uint, uint, nint, uint, ulong*, int>)Slot(
            value: device,
            index: 80);

        var stats = (delegate* unmanaged[Stdcall]<nint, ulong, uint, uint*, nint, int>)Slot(
            value: device,
            index: 81);

        Check(
            result: interval(
                device,
                0,
                5_000_000,
                2,
                0),
            operation: "SetFrameInterval");

        Check(
            result: schedule(
                device,
                0,
                0,
                0,
                0),
            operation: "ScheduleFrameEvent");

        ulong token = 0;

        if (wait(
                device,
                0,
                0,
                0,
                2,
                &token)
            != 1
            || token == 0)
        {
            throw new InvalidOperationException(message: "Frame timeout/token ABI check failed.");
        }

        var previous = token;

        Check(
            result: interval(
                device,
                0,
                2_000,
                2,
                0),
            operation: "Set short frame interval");

        if (wait(
                device,
                0,
                200,
                0,
                0,
                &token)
            != 0
            || token <= previous)
        {
            throw new InvalidOperationException(message: "Frame wait/token ABI check failed.");
        }

        uint count = 7;

        Check(
            result: stats(
                device,
                token,
                0,
                &count,
                0),
            operation: "Frame statistics");

        if (count != 0)
        {
            throw new InvalidOperationException(message: "Unexpected frame statistics.");
        }

        Check(
            result: interval(
                device,
                0,
                0,
                2,
                0),
            operation: "Restore default frame interval");

        var dxgiId = new Guid(g: "54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        var dxgi = (nint)0;
        var adapter = (nint)0;
        var output = (nint)0;

        try
        {
            var query = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(
                value: device,
                index: 0);

            Check(
                result: query(
                    device,
                    &dxgiId,
                    &dxgi),
                operation: "DXGI device query");

            Check(
                result: ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(
                    value: dxgi,
                    index: 7))(
                    dxgi,
                    &adapter),
                operation: "GetAdapter");

            var enumerate = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(
                value: adapter,
                index: 7);

            Check(
                result: enumerate(
                    adapter,
                    0,
                    &output),
                operation: "EnumOutputs");

            var modes = (delegate* unmanaged[Stdcall]<nint, uint, uint, uint*, uint*, int>)Slot(
                value: output,
                index: 21);

            count = 0;

            Check(
                result: modes(
                    output,
                    0,
                    0,
                    &count,
                    null),
                operation: "Display mode count");

            var mode = stackalloc uint[8];

            if (count != 1)
            {
                throw new InvalidOperationException(message: "Unexpected logical display count.");
            }

            Check(
                result: modes(
                    output,
                    0,
                    0,
                    &count,
                    mode),
                operation: "Display mode description");

            if (mode[0] != 3840 || mode[1] != 2160 || mode[2] != 60 || mode[3] != 1)
            {
                throw new InvalidOperationException(message: "Unexpected logical display mode.");
            }
        }
        finally
        {
            Release(value: ref output);

            Release(value: ref adapter);

            Release(value: ref dxgi);
        }
    }

    private static nint Slot(
        nint value,
        int index)
    {
        return (*(nint**)value)[index];
    }

    private static void Release(
        ref nint value)
    {
        if (value == 0)
        {
            return;
        }

        var release = (delegate* unmanaged[Stdcall]<nint, uint>)Slot(
            value: value,
            index: 2);

        _ = release(value);

        value = 0;
    }

    private static void Check(
        int result,
        string operation)
    {
        if (result < 0)
        {
            throw new InvalidOperationException(message: $"{operation}: HRESULT 0x{unchecked((uint)result):X8}.");
        }
    }
}
