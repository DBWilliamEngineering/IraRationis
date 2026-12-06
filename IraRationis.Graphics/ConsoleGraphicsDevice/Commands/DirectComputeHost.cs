// SPDX-License-Identifier: GPL-3.0-or-later
// Independently authored guest/host queue-kind translation. Guest ordering is unchanged.

using System.Collections.Immutable;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Device.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const uint GuestDirectKind = 0;
    private const uint GuestComputeKind = 2;
    private static readonly bool DirectComputeHostEnabled =
        Environment.GetEnvironmentVariable("IRX_DIRECT_COMPUTE_HOST") == "1";

    private static uint NativeExecutionKind(uint guestKind)
    {
        if (DirectComputeHostEnabled && guestKind == GuestComputeKind)
        {
            return GuestDirectKind;
        }

        return guestKind;
    }

    private static bool CanExecuteDirectCompute(nint list)
    {
        // A guest COPY/BUNDLE/unknown type is never admitted by this helper.
        var guestKind = *(uint*)(list + 0x10);

        return IsBufferStoreCommandList(guestKind) && NativeExecutionKind(guestKind) == GuestDirectKind;
    }

    // The normal native allocator/list factory and segmented recreation path must
    // agree on host type. Run actual GPU mip readbacks on a guest compute queue.
    private static void VerifyDirectComputeHostProbe(nint device)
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
        var word = (ulong*)NativeMemory.AllocZeroed((nuint)sizeof(ulong));
        nint queue = 0, allocator = 0, list = 0;

        try
        {
            CheckHostResult(NewQueue(&description, &queueId, &queue), "direct compute guest queue");
            CheckHostResult(createAllocator(device, GuestComputeKind, &allocatorId, &allocator),
                "direct compute guest allocator");
            CheckHostResult(NewList(0, GuestComputeKind, allocator, 0, &listId, &list),
                "direct compute guest list");

            if (*(uint*)(queue + 0x10) != GuestComputeKind || *(uint*)(allocator + 0x10) != GuestComputeKind ||
                *(uint*)(list + 0x10) != GuestComputeKind || !CanExecuteDirectCompute(list))
            {
                throw new InvalidOperationException("Guest compute kind was not preserved.");
            }

            VerifyNativeDirectList(Host(list));
            RecordMemoryWrite(list, (ulong)word, 42, 8, 0);
            VerifyNativeDirectList(Host(list));
            CheckHostResult(close(list), "direct compute close");
            Submit(queue, 1, &list);
            AwaitProbeQueueCompletion(queue);

            if (*word != 42)
            {
                throw new InvalidOperationException("Direct compute segmented publication failed.");
            }

            // Existing asymmetric-input pixel oracle, native dispatch and actual readback.
            VerifyWaveMipReductionGpu(Host(queue));
            Console.WriteLine("[graphics-probe] IRX-DIRECT-COMPUTE guest identity, segment type and GPU mip readback passed.");
        }
        finally
        {
            if (queue != 0)
            {
                AwaitProbeQueueCompletion(queue);
            }

            if (list != 0)
            {
                _ = Drop(list);
            }

            if (allocator != 0)
            {
                _ = Drop(allocator);
            }

            if (queue != 0)
            {
                _ = Drop(queue);
            }

            NativeMemory.Free(word);
        }
    }

    private static void VerifyWaveMipBackingComparison()
    {
        var contiguous = ImmutableArray.Create((1UL, 0UL, 4096UL));
        var split = ImmutableArray.Create((1UL, 0UL, 2048UL), (1UL, 2048UL, 2048UL));
        var reversed = ImmutableArray.Create((1UL, 2048UL, 2048UL), (1UL, 0UL, 2048UL));
        var overlap = ImmutableArray.Create((1UL, 0UL, 2048UL), (1UL, 1024UL, 2048UL));

        if (!WaveMipBackingMatches(contiguous, split) || WaveMipBackingMatches(contiguous, reversed) ||
            WaveMipBackingMatches(contiguous, overlap) || !WaveMipBackingMatches(default, default) ||
            WaveMipBackingMatches(default, split))
        {
            throw new InvalidOperationException("Wave mip physical backing identity contract failed.");
        }
    }

    private static void VerifyNativeDirectList(nint host)
    {
        // ID3D12CommandList::GetType follows ID3D12DeviceChild's eight slots.
        var nativeKind = ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(host, 8))(host);

        if (nativeKind != GuestDirectKind)
        {
            throw new InvalidOperationException("Native compute translation did not create a DIRECT list.");
        }
    }
}
