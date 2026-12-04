/*
 * @file CommandStateAbi.cs
 * @description Publishes guest command-list state entry points for the supported console ABIs.
 * @author Damon William
 * @date 2026-12-04
 * @details Validates native argument ranges before transferring state to the managed command recorder.
 */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Commands.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int AllocatorCallbackSlot = 9;
    private const int PipelineStateSlot = 25;
    private const int DescriptorHeapsSlot = 32;
    private const int ComputeRootSignatureSlot = 33;
    private const int GraphicsRootSignatureSlot = 34;
    private const int ComputeRootTableSlot = 35;
    private const int GraphicsRootTableSlot = 36;
    private const int ComputeRootConstantSlot = 37;
    private const int GraphicsRootConstantSlot = 38;
    private const int ComputeRootConstantsSlot = 39;
    private const int GraphicsRootConstantsSlot = 40;
    private const int ComputeRootCbvSlot = 41;
    private const int GraphicsRootCbvSlot = 42;
    private const int ComputeRootSrvSlot = 43;
    private const int GraphicsRootSrvSlot = 44;
    private const int ComputeRootUavSlot = 45;
    private const int GraphicsRootUavSlot = 46;
    private const int IndexBufferSlot = 47;
    private const int VertexBuffersSlot = 48;
    private const int RenderTargetsSlot = 50;
    private const uint GuestMaximumBoundRenderTargets = 8;
    private const uint GuestMaximumBoundDescriptorHeaps = 2;
    private const uint RootCbvKind = 0;
    private const uint RootSrvKind = 1;
    private const uint RootUavKind = 2;

    private static readonly (int Slot, nint Address)[] CommandStateEntries =
    [
        (PipelineStateSlot, (nint)(delegate* unmanaged[Stdcall]<nint, nint, void>)&SetGuestPipeline),
        (DescriptorHeapsSlot, (nint)(delegate* unmanaged[Stdcall]<nint, uint, nint*, void>)&SetGuestDescriptorHeaps),
        (ComputeRootSignatureSlot, (nint)(delegate* unmanaged[Stdcall]<nint, nint, void>)&SetGuestComputeRoot),
        (GraphicsRootSignatureSlot, (nint)(delegate* unmanaged[Stdcall]<nint, nint, void>)&SetGuestGraphicsRoot),
        (ComputeRootTableSlot, (nint)(delegate* unmanaged[Stdcall]<nint, uint, ulong, void>)&SetGuestComputeTable),
        (GraphicsRootTableSlot, (nint)(delegate* unmanaged[Stdcall]<nint, uint, ulong, void>)&SetGuestGraphicsTable),
        (ComputeRootConstantSlot, (nint)(delegate* unmanaged[Stdcall]<nint, uint, uint, uint, void>)&SetGuestComputeConstant),
        (GraphicsRootConstantSlot, (nint)(delegate* unmanaged[Stdcall]<nint, uint, uint, uint, void>)&SetGuestGraphicsConstant),
        (ComputeRootConstantsSlot, (nint)(delegate* unmanaged[Stdcall]<nint, uint, uint, uint*, uint, void>)&SetGuestComputeConstants),
        (GraphicsRootConstantsSlot, (nint)(delegate* unmanaged[Stdcall]<nint, uint, uint, uint*, uint, void>)&SetGuestGraphicsConstants),
        (ComputeRootCbvSlot, (nint)(delegate* unmanaged[Stdcall]<nint, uint, ulong, void>)&SetGuestComputeCbv),
        (GraphicsRootCbvSlot, (nint)(delegate* unmanaged[Stdcall]<nint, uint, ulong, void>)&SetGuestGraphicsCbv),
        (ComputeRootSrvSlot, (nint)(delegate* unmanaged[Stdcall]<nint, uint, ulong, void>)&SetGuestComputeSrv),
        (GraphicsRootSrvSlot, (nint)(delegate* unmanaged[Stdcall]<nint, uint, ulong, void>)&SetGuestGraphicsSrv),
        (ComputeRootUavSlot, (nint)(delegate* unmanaged[Stdcall]<nint, uint, ulong, void>)&SetGuestComputeUav),
        (GraphicsRootUavSlot, (nint)(delegate* unmanaged[Stdcall]<nint, uint, ulong, void>)&SetGuestGraphicsUav),
        (IndexBufferSlot, (nint)(delegate* unmanaged[Stdcall]<nint, RecordedBufferView*, void>)&SetGuestIndexBuffer),
        (VertexBuffersSlot, (nint)(delegate* unmanaged[Stdcall]<nint, uint, uint, RecordedBufferView*, void>)&SetGuestVertexBuffers),
        (RenderTargetsSlot, (nint)(delegate* unmanaged[Stdcall]<nint, uint, ulong*, int, ulong*, void>)&SetGuestRenderTargets)
    ];

    private static nint AllocationCallbackAddress
    {
        get
        {
            return (nint)(delegate* unmanaged[Stdcall]<int>)&AcceptAllocatorCallback;
        }
    }

    private static void RegisterCommandStateMethods(nint* table)
    {
        foreach (var entry in CommandStateEntries)
        {
            table[entry.Slot] = entry.Address;
        }
    }

    private static void ValidateCommandStateRegistration()
    {
        const int guestBufferViewBytes = 16;

        if (((nint*)_allocatorTable)[AllocatorCallbackSlot] != AllocationCallbackAddress ||
            sizeof(RecordedBufferView) != guestBufferViewBytes)
        {
            throw new InvalidOperationException("Allocator callback or buffer view ABI registration failed.");
        }

        foreach (var entry in CommandStateEntries)
        {
            if (((nint*)_listOld)[entry.Slot] != entry.Address || ((nint*)_listNew)[entry.Slot] != entry.Address)
            {
                throw new InvalidOperationException($"Command state ABI registration failed at slot 0x{entry.Slot * IntPtr.Size:X}.");
            }
        }
    }

    private static string? CommandStateStatus(string kind, int slot)
    {
        switch (kind)
        {
            case "allocator" when slot == AllocatorCallbackSlot:
                return "registered-compatibility-noop";

            case "list-old" or "list-new":
            {
                if (CommandStateEntries.Any(entry => entry.Slot == slot))
                {
                    return "registered-cpu-only";
                }

                break;
            }
        }

        return null;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int AcceptAllocatorCallback()
    {
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void SetGuestPipeline(nint list, nint pipeline)
    {
        BindPipelineCore(list, pipeline);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void SetGuestDescriptorHeaps(nint list, uint count, nint* heaps)
    {
        if (count > GuestMaximumBoundDescriptorHeaps || (count != 0 && heaps == null))
        {
            Environment.FailFast("[graphics] Invalid shader descriptor heap count.");
        }

        BindDescriptorHeapsCore(list, new ReadOnlySpan<nint>(heaps, (int)count));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void SetGuestComputeRoot(nint list, nint root)
    {
        BindRootCore(list, root, compute: true);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void SetGuestGraphicsRoot(nint list, nint root)
    {
        BindRootCore(list, root, compute: false);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void SetGuestComputeTable(nint list, uint slot, ulong handle)
    {
        BindTableCore(list, slot, handle, compute: true);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void SetGuestGraphicsTable(nint list, uint slot, ulong handle)
    {
        BindTableCore(list, slot, handle, compute: false);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void SetGuestComputeConstant(nint list, uint slot, uint value, uint offset)
    {
        BindConstantsCore(list, slot, 1, &value, offset, compute: true);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void SetGuestGraphicsConstant(nint list, uint slot, uint value, uint offset)
    {
        BindConstantsCore(list, slot, 1, &value, offset, compute: false);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void SetGuestComputeConstants(nint list, uint slot, uint count, uint* values, uint offset)
    {
        BindConstantsCore(list, slot, count, values, offset, compute: true);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void SetGuestGraphicsConstants(nint list, uint slot, uint count, uint* values, uint offset)
    {
        BindConstantsCore(list, slot, count, values, offset, compute: false);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void SetGuestComputeCbv(nint list, uint slot, ulong address)
    {
        BindViewCore(list, slot, address, compute: true, RootCbvKind);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void SetGuestGraphicsCbv(nint list, uint slot, ulong address)
    {
        BindViewCore(list, slot, address, compute: false, RootCbvKind);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void SetGuestComputeSrv(nint list, uint slot, ulong address)
    {
        BindViewCore(list, slot, address, compute: true, RootSrvKind);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void SetGuestGraphicsSrv(nint list, uint slot, ulong address)
    {
        BindViewCore(list, slot, address, compute: false, RootSrvKind);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void SetGuestComputeUav(nint list, uint slot, ulong address)
    {
        BindViewCore(list, slot, address, compute: true, RootUavKind);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void SetGuestGraphicsUav(nint list, uint slot, ulong address)
    {
        BindViewCore(list, slot, address, compute: false, RootUavKind);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void SetGuestIndexBuffer(nint list, RecordedBufferView* view)
    {
        BindIndexBufferCore(list, view == null ? null : *view);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void SetGuestVertexBuffers(nint list, uint firstSlot, uint count, RecordedBufferView* views)
    {
        if (firstSlot > MaximumVertexViews || count > MaximumVertexViews - firstSlot)
        {
            Environment.FailFast("[graphics] Invalid vertex buffer range.");
        }

        var source = views == null
            ? ReadOnlySpan<RecordedBufferView>.Empty
            : new ReadOnlySpan<RecordedBufferView>(views, (int)count);

        BindVertexBuffersCore(list, firstSlot, count, source);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void SetGuestRenderTargets(nint list, uint count, ulong* handles, int contiguous, ulong* depth)
    {
        if (count > GuestMaximumBoundRenderTargets || (count != 0 && handles == null))
        {
            Environment.FailFast("[graphics] Invalid render target count.");
        }

        var handleCount = contiguous != 0 && count != 0
            ? 1
            : (int)count;

        BindRenderTargetsCore(list, (int)count, new ReadOnlySpan<ulong>(handles, handleCount), contiguous != 0,
            depth == null
                ? null
                : *depth);
    }
}
