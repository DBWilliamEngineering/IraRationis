// /*
//  * @file DirectComputeHost.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Commands\DirectComputeHost.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Collections.Immutable;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Device.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const uint GuestDirectKind = 0;

    private const uint GuestComputeKind = 2;

    private static readonly bool DirectComputeHostEnabled =
        Environment.GetEnvironmentVariable(variable: "IRX_DIRECT_COMPUTE_HOST") == "1";

    private static uint NativeExecutionKind(
        uint guestKind)
    {
        if (DirectComputeHostEnabled && guestKind == GuestComputeKind)
        {
            return GuestDirectKind;
        }

        return guestKind;
    }

    private static bool CanExecuteDirectCompute(
        nint list)
    {
        // A guest COPY/BUNDLE/unknown type is never admitted by this helper.
        var guestKind = *(uint*)(list + 0x10);

        return IsBufferStoreCommandList(listType: guestKind)
            && NativeExecutionKind(guestKind: guestKind) == GuestDirectKind;
    }

    // The normal native allocator/list factory and segmented recreation path must
    // agree on host type. Run actual GPU mip readbacks on a guest compute queue.
    private static void VerifyDirectComputeHostProbe(
        nint device)
    {
        if (!DirectComputeHostEnabled)
        {
            return;
        }

        VerifyWaveMipBackingComparison();

        var description = new GraphicsQueueDescription { Kind = GuestComputeKind, Nodes = 1 };
        var queueId = QueueId;
        var allocatorId = AllocatorId;
        var listId = HostListId;
        var createAllocator = (delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)&CreateAllocator;
        var close = (delegate* unmanaged[Stdcall]<nint, int>)&CloseList;
        var word = (ulong*)NativeMemory.AllocZeroed(byteCount: sizeof(ulong));
        nint queue = 0, allocator = 0, list = 0;

        try
        {
            CheckHostResult(
                resultCode: NewQueue(
                    description: &description,
                    iid: &queueId,
                    output: &queue),
                operation: "direct compute guest queue");

            CheckHostResult(
                resultCode: createAllocator(
                    device,
                    GuestComputeKind,
                    &allocatorId,
                    &allocator),
                operation: "direct compute guest allocator");

            CheckHostResult(
                resultCode: NewList(
                    nodes: 0,
                    kind: GuestComputeKind,
                    allocator: allocator,
                    pipeline: 0,
                    iid: &listId,
                    output: &list),
                operation: "direct compute guest list");

            if (*(uint*)(queue + 0x10) != GuestComputeKind
                || *(uint*)(allocator + 0x10) != GuestComputeKind
                || *(uint*)(list + 0x10) != GuestComputeKind
                || !CanExecuteDirectCompute(list: list))
            {
                throw new InvalidOperationException(message: "Guest compute kind was not preserved.");
            }

            VerifyNativeDirectList(host: Host(value: list));

            RecordMemoryWrite(
                self: list,
                address: (ulong)word,
                value: 42,
                bytes: 8,
                flags: 0);

            VerifyNativeDirectList(host: Host(value: list));

            CheckHostResult(
                resultCode: close(list),
                operation: "direct compute close");

            Submit(
                self: queue,
                count: 1,
                lists: &list);

            AwaitProbeQueueCompletion(queue: queue);

            if (*word != 42)
            {
                throw new InvalidOperationException(message: "Direct compute segmented publication failed.");
            }

            // Existing asymmetric-input pixel oracle, native dispatch and actual readback.
            VerifyWaveMipReductionGpu(queue: Host(value: queue));

            Console.WriteLine(
                value: "[graphics-probe] IRX-DIRECT-COMPUTE guest identity, segment type and GPU mip readback passed.");
        }
        finally
        {
            if (queue != 0)
            {
                AwaitProbeQueueCompletion(queue: queue);
            }

            if (list != 0)
            {
                _ = Drop(value: list);
            }

            if (allocator != 0)
            {
                _ = Drop(value: allocator);
            }

            if (queue != 0)
            {
                _ = Drop(value: queue);
            }

            NativeMemory.Free(ptr: word);
        }
    }

    private static void VerifyWaveMipBackingComparison()
    {
        var contiguous = ImmutableArray.Create(item: (1UL, 0UL, 4096UL));

        var split = ImmutableArray.Create(
            item1: (1UL, 0UL, 2048UL),
            item2: (1UL, 2048UL, 2048UL));

        var reversed = ImmutableArray.Create(
            item1: (1UL, 2048UL, 2048UL),
            item2: (1UL, 0UL, 2048UL));

        var overlap = ImmutableArray.Create(
            item1: (1UL, 0UL, 2048UL),
            item2: (1UL, 1024UL, 2048UL));

        if (!WaveMipBackingMatches(
                current: contiguous,
                recorded: split)
            || WaveMipBackingMatches(
                current: contiguous,
                recorded: reversed)
            || WaveMipBackingMatches(
                current: contiguous,
                recorded: overlap)
            || !WaveMipBackingMatches(
                current: default(ImmutableArray<(ulong SectionId, ulong ByteOffset, ulong ByteLength)>),
                recorded: default(ImmutableArray<(ulong SectionId, ulong ByteOffset, ulong ByteLength)>))
            || WaveMipBackingMatches(
                current: default(ImmutableArray<(ulong SectionId, ulong ByteOffset, ulong ByteLength)>),
                recorded: split))
        {
            throw new InvalidOperationException(message: "Wave mip physical backing identity contract failed.");
        }
    }

    private static void VerifyNativeDirectList(
        nint host)
    {
        // ID3D12CommandList::GetType follows ID3D12DeviceChild's eight slots.
        var nativeKind = ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(
            value: host,
            index: 8))(host);

        if (nativeKind != GuestDirectKind)
        {
            throw new InvalidOperationException(message: "Native compute translation did not create a DIRECT list.");
        }
    }
}
