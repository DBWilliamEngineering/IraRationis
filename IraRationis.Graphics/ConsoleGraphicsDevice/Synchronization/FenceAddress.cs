// /*
//  * @file FenceAddress.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Synchronization\FenceAddress.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    // The existing console fence contains an aligned 64-bit completion value
    // at +0x10, creation flags at +0x18, and the private host pointer at +0x20.
    private const int FenceValueOffset = 0x10;

    private const int FenceAddressSlot = 12;

    private const int FenceMirrorIntervalMilliseconds = 2;

    private static readonly Lock FenceAddressGate = new();

    private static readonly Dictionary<ulong, nint> ExportedFenceAddresses = new();

    private static readonly AutoResetEvent FenceMirrorWake = new(initialState: false);

    private static Thread? _fenceMirrorWorker;

    private static int _exportedFenceCount;

    private static int _fenceAddressReported;

    private static ulong FenceValueAddress(
        nint fence)
    {
        return (nuint)(fence + FenceValueOffset);
    }

    private static bool IsLiveFence(
        nint fence)
    {
        return fence != 0
            && LiveObjects.TryGetValue(
                key: fence,
                value: out var table)
            && table == _fenceTable;
    }

    // The native D3D12 fence remains authoritative. Publish the observed value,
    // not the last submitted value or a monotonic maximum (D3D12 fences can rewind).
    // Skip unchanged stores to reduce cache-line invalidation by the observer.
    private static ulong RefreshFenceMirror(
        nint fence)
    {
        var host = (ID3D12Fence*)Host(value: fence);
        var observed = host->GetCompletedValue();

        if (observed == ulong.MaxValue)
        {
            Environment.FailFast(
                message: "[graphics] Native fence reports device removal; guest completion not published.");
        }

        ref var mirror = ref *(ulong*)(fence + FenceValueOffset);

        if (Volatile.Read(location: ref mirror) != observed)
        {
            Volatile.Write(
                location: ref mirror,
                value: observed);

            WakeCommandMemoryWaiters(address: FenceValueAddress(fence: fence));
        }

        return observed;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static ulong GetFenceGpuAddress(
        nint self)
    {
        lock (FenceAddressGate)
        {
            if (!IsLiveFence(fence: self) || Host(value: self) == 0)
            {
                return 0;
            }

            var address = FenceValueAddress(fence: self);

            if ((address & 7UL) != 0)
            {
                Environment.FailFast(message: "[graphics] Fence value is not aligned to eight bytes.");
            }

            _ = RefreshFenceMirror(fence: self);

            if (ExportedFenceAddresses.TryAdd(
                    key: address,
                    value: self))
            {
                Volatile.Write(
                    location: ref _exportedFenceCount,
                    value: ExportedFenceAddresses.Count);

                if (_fenceMirrorWorker == null)
                {
                    _fenceMirrorWorker = new Thread(start: RunFenceMirrorObserver)
                    {
                        IsBackground = true,
                        Name = "IRX fence address observer"
                    };

                    _fenceMirrorWorker.Start();
                }

                _ = FenceMirrorWake.Set();
            }

            if (Interlocked.Exchange(
                    location1: ref _fenceAddressReported,
                    value: 1)
                == 0)
            {
                Console.Error.WriteLine(
                    value:
                    "[graphics] IRX-GFX-FENCE-R5 active: aligned guest fence mirror; host completion is authoritative.");
            }

            // This is a guest CPU-address alias, NOT a hardware D3D12 GPU VA.
            // It remains valid only while the guest owns a reference to the fence.
            return address;
        }
    }

    private static void RunFenceMirrorObserver()
    {
        for (;;)
        {
            int delay;

            lock (FenceAddressGate)
            {
                foreach (var fence in ExportedFenceAddresses.Values)
                {
                    if (!IsLiveFence(fence: fence))
                    {
                        Environment.FailFast(message: "[graphics] Exported fence lifetime invariant violated.");
                    }

                    _ = RefreshFenceMirror(fence: fence);
                }

                delay = ExportedFenceAddresses.Count == 0
                    ? Timeout.Infinite
                    : FenceMirrorIntervalMilliseconds;
            }

            // One observer for the whole process, sleeping when no addresses
            // are exported. No per-signal allocations or GPU queue waits.
            _ = FenceMirrorWake.WaitOne(millisecondsTimeout: delay);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint ReleaseAddressableFence(
        nint self)
    {
        return ReleaseAddressableFenceCore(self: self);
    }

    private static uint ReleaseAddressableFenceCore(
        nint self)
    {
        lock (FenceAddressGate)
        {
            if (!IsLiveFence(fence: self))
            {
                return 0;
            }

            var address = FenceValueAddress(fence: self);

            // Final native release and observer access are serialized. Never
            // dereference the guest object after Drop reports zero references.
            var remaining = Drop(value: self);

            if (remaining != 0 || !ExportedFenceAddresses.Remove(key: address))
            {
                return remaining;
            }

            Volatile.Write(
                location: ref _exportedFenceCount,
                value: ExportedFenceAddresses.Count);

            _ = FenceMirrorWake.Set();

            return remaining;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static ulong ReadAddressableFence(
        nint self)
    {
        lock (FenceAddressGate)
        {
            return IsLiveFence(fence: self)
                ? RefreshFenceMirror(fence: self)
                : ulong.MaxValue;
        }
    }

    private static int SignalFenceAndRefresh(
        nint self,
        ulong value)
    {
        var resultCode = ((ID3D12Fence*)Host(value: self))->Signal(Value: value);

        if (resultCode >= 0)
        {
            _ = RefreshFenceMirror(fence: self);
        }

        return resultCode;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int SignalAddressableFence(
        nint self,
        ulong value)
    {
        lock (FenceAddressGate)
        {
            return IsLiveFence(fence: self)
                ? SignalFenceAndRefresh(
                    self: self,
                    value: value)
                : InvalidArgument;
        }
    }

    private static bool TryResolveFenceAddress(
        ulong address,
        int bytes,
        out nint fence,
        out int shift)
    {
        // Caller holds FenceAddressGate. Only the complete value or an aligned
        // 32-bit half is supported; no unrelated bytes in the object are aliased.
        fence = 0;

        shift = (int)(address & 7UL) * 8;

        if ((bytes == 8 && shift != 0) || (bytes == 4 && shift is not (0 or 32)) || bytes is not (4 or 8))
        {
            return false;
        }

        return ExportedFenceAddresses.TryGetValue(
            key: address & ~7UL,
            value: out fence);
    }

    private static bool TryReadFenceAddress(
        ulong address,
        int bytes,
        out ulong value)
    {
        value = 0;

        if (Volatile.Read(location: ref _exportedFenceCount) == 0)
        {
            return false;
        }

        lock (FenceAddressGate)
        {
            if (!TryResolveFenceAddress(
                    address: address,
                    bytes: bytes,
                    fence: out var fence,
                    shift: out var shift))
            {
                return false;
            }

            var observed = RefreshFenceMirror(fence: fence);

            value = bytes == 8
                ? observed
                : (uint)(observed >> shift);

            return true;
        }
    }

    private static bool TryPublishFenceAddress(
        ulong address,
        ulong value,
        int bytes)
    {
        if (Volatile.Read(location: ref _exportedFenceCount) == 0)
        {
            return false;
        }

        lock (FenceAddressGate)
        {
            if (!TryResolveFenceAddress(
                    address: address,
                    bytes: bytes,
                    fence: out var fence,
                    shift: out var shift))
            {
                return false;
            }

            // The command-memory boundary has already waited for preceding GPU
            // work. A guest packet write to a fence must update its native fence
            // too, so subsequent host queue waits and host events can complete.
            if (bytes == 4)
            {
                var previous = RefreshFenceMirror(fence: fence);

                if (previous == ulong.MaxValue)
                {
                    Environment.FailFast(
                        message: "[graphics] Cannot merge a partial fence write after device removal.");
                }

                var mask = (ulong)uint.MaxValue << shift;

                value = (previous & ~mask) | ((ulong)(uint)value << shift);
            }

            var resultCode = SignalFenceAndRefresh(
                self: fence,
                value: value);

            if (resultCode < 0)
            {
                Environment.FailFast(
                    message:
                    $"[graphics] Deferred fence write failed: address=0x{address:X}, HRESULT=0x{resultCode:X8}.");
            }

            return true;
        }
    }

    private static void RegisterFenceAddressMethods()
    {
        var fence = (nint*)_fenceTable;

        fence[2] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&ReleaseAddressableFence;

        fence[8] = (nint)(delegate* unmanaged[Stdcall]<nint, ulong>)&ReadAddressableFence;

        fence[10] = (nint)(delegate* unmanaged[Stdcall]<nint, ulong, int>)&SignalAddressableFence;

        fence[FenceAddressSlot] = (nint)(delegate* unmanaged[Stdcall]<nint, ulong>)&GetFenceGpuAddress;
    }

    private static void ValidateFenceAddressRegistration()
    {
        var fence = (nint*)_fenceTable;

        if (FenceValueOffset % sizeof(ulong) != 0
            || FenceValueOffset + sizeof(ulong) > FenceHost
            || fence[2] != (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&ReleaseAddressableFence
            || fence[8] != (nint)(delegate* unmanaged[Stdcall]<nint, ulong>)&ReadAddressableFence
            || fence[10] != (nint)(delegate* unmanaged[Stdcall]<nint, ulong, int>)&SignalAddressableFence
            || fence[FenceAddressSlot] != (nint)(delegate* unmanaged[Stdcall]<nint, ulong>)&GetFenceGpuAddress)
        {
            throw new InvalidOperationException(message: "Addressable fence ABI registration failed.");
        }

        var getAddress = (delegate* unmanaged[Stdcall]<nint, ulong>)fence[FenceAddressSlot];

        if (getAddress(0) != 0)
        {
            throw new InvalidOperationException(message: "Null fence address probe failed.");
        }

        Console.WriteLine(value: "[graphics-probe] Fence address registration passed (CPU ABI only).");
    }

    internal static void VerifyFenceAddressProbeCleanup()
    {
        lock (FenceAddressGate)
        {
            if (ExportedFenceAddresses.Count != 0 || Volatile.Read(location: ref _exportedFenceCount) != 0)
            {
                throw new InvalidOperationException(
                    message: "Released fence remains registered with the address observer.");
            }
        }

        Console.WriteLine(value: "[graphics-probe] Addressable fence release and observer registry cleanup passed.");
    }

    // Invoked from DeviceProbe for both queue ABIs. A blocked native queue is
    // used to distinguish submitted values from actual GPU completion.
    internal static void VerifyFenceAddressHostProbe(
        nint device,
        nint queue,
        nint fence)
    {
        var getAddress = (delegate* unmanaged[Stdcall]<nint, ulong>)Slot(
            value: fence,
            index: FenceAddressSlot);

        var cpuSignal = (delegate* unmanaged[Stdcall]<nint, ulong, int>)Slot(
            value: fence,
            index: 10);

        var address = getAddress(fence);

        if (address == 0
            || address != getAddress(fence)
            || (address & 7UL) != 0
            || Volatile.Read(location: ref *(ulong*)(nuint)address) != 0)
        {
            throw new InvalidOperationException(
                message: "Guest fence address is not stable, aligned, and initialized.");
        }

        var create = (delegate* unmanaged[Stdcall]<nint, ulong, uint, Guid*, nint*, int>)Slot(
            value: device,
            index: 36);

        var id = FenceId;

        nint gate = 0;

        CheckHostResult(
            resultCode: create(
                device,
                0,
                0,
                &id,
                &gate),
            operation: "Fence address probe gate");

        var newer = Table(value: queue) == _queueNew;

        var queueWait = (delegate* unmanaged[Stdcall]<nint, nint, ulong, int>)Slot(
            value: queue,
            index: newer
                ? 17
                : 15);

        var queueSignal = (delegate* unmanaged[Stdcall]<nint, nint, ulong, int>)Slot(
            value: queue,
            index: newer
                ? 16
                : 14);

        var gateSignal = (delegate* unmanaged[Stdcall]<nint, ulong, int>)Slot(
            value: gate,
            index: 10);

        try
        {
            CheckHostResult(
                resultCode: queueWait(
                    queue,
                    gate,
                    1),
                operation: "Fence address probe queue gate");

            CheckHostResult(
                resultCode: queueSignal(
                    queue,
                    fence,
                    7),
                operation: "Fence address probe queued signal");

            if (Volatile.Read(location: ref *(ulong*)(nuint)address) != 0)
            {
                throw new InvalidOperationException(message: "Fence mirror published an incomplete GPU signal.");
            }

            CheckHostResult(
                resultCode: gateSignal(
                    gate,
                    1),
                operation: "Fence address probe open gate");

            var started = Stopwatch.GetTimestamp();

            while (Volatile.Read(location: ref *(ulong*)(nuint)address) != 7)
            {
                if (Stopwatch.GetElapsedTime(startingTimestamp: started) >= TimeSpan.FromSeconds(seconds: 10))
                {
                    Environment.FailFast(
                        message: "[graphics-probe] Addressable fence GPU completion did not reach guest memory.");
                }

                Thread.Sleep(millisecondsTimeout: 1);
            }

            const ulong written = 0x1122334455667788UL;

            PublishMemory(
                address: address,
                value: written,
                bytes: 8);

            if (((ID3D12Fence*)Host(value: fence))->GetCompletedValue() != written
                || Volatile.Read(location: ref *(ulong*)(nuint)address) != written)
            {
                throw new InvalidOperationException(message: "Deferred fence publication did not update both domains.");
            }

            PublishMemory(
                address: address + 4,
                value: 0xAABBCCDD,
                bytes: 4);

            const ulong merged = 0xAABBCCDD55667788UL;

            if (!TryReadMemory(
                    address: address,
                    bytes: 8,
                    value: out var observed)
                || observed != merged
                || !TryReadMemory(
                    address: address + 4,
                    bytes: 4,
                    value: out var upper)
                || upper != 0xAABBCCDD
                || ((ID3D12Fence*)Host(value: fence))->GetCompletedValue() != merged)
            {
                throw new InvalidOperationException(message: "Partial fence address write/read failed.");
            }

            // Native fences may rewind; leave the existing graphics probe's
            // fence at its original value for its later event-at-42 test.
            CheckHostResult(
                resultCode: cpuSignal(
                    fence,
                    0),
                operation: "Fence address probe rewind");

            if (Volatile.Read(location: ref *(ulong*)(nuint)address) != 0)
            {
                throw new InvalidOperationException(message: "Fence mirror did not reflect a rewind.");
            }
        }
        finally
        {
            // Never leave a GPU wait blocked or destroy its fence while queued.
            var resultCode = gateSignal(
                gate,
                1);

            if (resultCode < 0)
            {
                Environment.FailFast(
                    message: $"[graphics-probe] Fence address gate release failed: 0x{resultCode:X8}.");
            }

            AwaitProbeQueueCompletion(queue: queue);

            _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(
                value: gate,
                index: 2))(gate);
        }

        Console.WriteLine(
            value:
            "[graphics-probe] Fence address, delayed native queue completion, deferred publication and rewind passed.");

        VerifyAsyncQueueDependencyProbe(device: device);
        VerifyDirectComputeHostProbe(device: device);
    }
}
