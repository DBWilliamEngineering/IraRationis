// /*
//  * @file AcpHalModule.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Acp\AcpHalModule\AcpHalModule.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.HLE.Audio.Acp.Models;
using IraRationis.HLE.Runtime.Models;

namespace IraRationis.HLE.Audio.Acp.AcpHalModule;

public static unsafe partial class AcpHalModule
{
    private const int InvalidArgument = unchecked((int)0x80070057);

    private const int OutOfMemory = unchecked((int)0x8007000E);

    private const int Failure = unchecked((int)0x80004005);

    private const int AlreadyAllocated = unchecked((int)0x8ACA0001);

    private const ulong DeviceBase = 0x10000;

    private const ulong DeviceEnd = 1UL << 32;

    private const int ContextCount = 6;

    private const int ContextHostOffset = 24;

    private const int ContextDeviceOffset = 72;

    private const int ContextDescriptionBytes = 96;

    private static readonly Lock HeapGate = new();

    private static readonly Lock ContextGate = new();

    private static readonly SortedList<nuint, AcpHalBlock> ByHost = new();

    private static readonly SortedList<uint, AcpHalBlock> ByDevice = new();

    private static readonly nuint[] ContextHosts = new nuint[ContextCount];

    private static bool _heapCreated;

    private static bool _contextsAllocated;

    public static HleModule Create()
    {
        return new HleModule(
            Name: "acphal",
            Dlls: ["acphal.dll"],
            Exports:
            [
                new HleExport(
                    Name: "AcpHalCreate",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<nint*, int>)&CreateAcp),
                new HleExport(
                    Name: "ApuCreateHeap",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<uint, uint, int>)&CreateHeap),
                new HleExport(
                    Name: "ApuAlloc",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<void**, uint*, uint, uint, uint, int>)&Allocate),
                new HleExport(
                    Name: "ApuFree",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<void*, void>)&Free),
                new HleExport(
                    Name: "ApuMapVirtualAddress",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<void*, uint>)&MapVirtualAddress),
                new HleExport(
                    Name: "ApuMapApuAddress",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<uint, void*>)&MapApuAddress),
                new HleExport(
                    Name: "ApuIsVirtualAddressValid",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<void*, uint, byte>)&IsVirtualAddressValid),
                new HleExport(
                    Name: "AcpHalAllocateShapeContexts",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<byte*, int>)&AllocateShapeContexts),
                new HleExport(
                    Name: "AcpHalReleaseShapeContexts",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<int>)&ReleaseShapeContexts)
            ]);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int CreateHeap(
        uint cached,
        uint nonCached)
    {
        if (cached == 0)
        {
            return InvalidArgument;
        }

        lock (HeapGate)
        {
            if (_heapCreated)
            {
                return AlreadyAllocated;
            }

            _heapCreated = true;
        }

        // Sizes are advisory, matching the reference implementation. Host
        // backing is allocated on demand, not reserved or zeroed here.
        Console.Error.WriteLine(
            value:
            $"[audio] IRX-ACP-R6: APU heap initialized; cached={cached}, nonCached={nonCached} (CPU backing, advisory sizes).");

        return 0;
    }

    // Search only the sorted live intervals. Translation is O(log n),
    // without a managed allocation or a per-byte translation table.
    private static int FloorIndex<TKey>(
        SortedList<TKey, AcpHalBlock> index,
        TKey address)
        where TKey : unmanaged, IComparable<TKey>
    {
        var low = 0;
        var high = index.Count;

        while (low < high)
        {
            var middle = low + ((high - low) >> 1);

            if (index
                    .GetKeyAtIndex(index: middle)
                    .CompareTo(other: address)
                <= 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low - 1;
    }

    private static ulong AlignUp(
        ulong value,
        uint alignment)
    {
        return (value + alignment - 1) & ~((ulong)alignment - 1);
    }

    // First fit over the complement of the live intervals. Free space is
    // implicit: deletion immediately merges adjacent gaps. Allocation and
    // deletion are O(n); hot-path address translation is O(log n).
    private static bool TryFindDeviceRange(
        uint size,
        uint alignment,
        out uint address)
    {
        var candidate = AlignUp(
            value: DeviceBase,
            alignment: alignment);

        for (var index = 0; index < ByDevice.Count; index++)
        {
            var block = ByDevice.GetValueAtIndex(index: index);

            if (candidate + size <= block.Device)
            {
                address = (uint)candidate;

                return true;
            }

            candidate = AlignUp(
                value: Math.Max(
                    val1: candidate,
                    val2: (ulong)block.Device + block.Size),
                alignment: alignment);
        }

        if (candidate + size <= DeviceEnd)
        {
            address = (uint)candidate;

            return true;
        }

        address = 0;

        return false;
    }

    private static int AllocateCore(
        void** output,
        uint* deviceAddress,
        uint size,
        uint alignment,
        bool contextOwned = false)
    {
        if (output == null)
        {
            return InvalidArgument;
        }

        *output = null;

        if (deviceAddress != null)
        {
            *deviceAddress = 0;
        }

        if (size == 0 || alignment < 4 || !BitOperations.IsPow2(value: alignment))
        {
            return InvalidArgument;
        }

        var effectiveAlignment = Math.Max(
            val1: 16U,
            val2: alignment);

        var roundedSize = AlignUp(
            value: size,
            alignment: effectiveAlignment);

        if (roundedSize > DeviceEnd - DeviceBase)
        {
            return OutOfMemory;
        }

        var memory = (void*)null;

        try
        {
            // Allocate and clear outside the index lock. No global lock is
            // held during potentially large host memory operations.
            memory = NativeMemory.AlignedAlloc(
                byteCount: (nuint)roundedSize,
                alignment: effectiveAlignment);

            if (memory == null)
            {
                return OutOfMemory;
            }

            NativeMemory.Clear(
                ptr: memory,
                byteCount: (nuint)roundedSize);

            lock (HeapGate)
            {
                if (!TryFindDeviceRange(
                        size: size,
                        alignment: effectiveAlignment,
                        address: out var address))
                {
                    return OutOfMemory;
                }

                // Reserve both metadata arrays before publishing either
                // index entry, so allocation failure cannot split the maps.
                EnsureCapacity(index: ByHost);

                EnsureCapacity(index: ByDevice);

                var block = new AcpHalBlock(
                    Host: (nuint)memory,
                    Device: address,
                    Size: size,
                    ContextOwned: contextOwned);

                ByHost.Add(
                    key: block.Host,
                    value: block);

                ByDevice.Add(
                    key: block.Device,
                    value: block);

                _heapCreated = true;

                *output = memory;

                if (deviceAddress != null)
                {
                    *deviceAddress = address;
                }

                memory = null; // Ownership transferred to the two indexes.
            }

            return 0;
        }
        catch (OutOfMemoryException)
        {
            return OutOfMemory;
        }
        finally
        {
            if (memory != null)
            {
                NativeMemory.AlignedFree(ptr: memory);
            }
        }
    }

    private static void EnsureCapacity<TKey>(
        SortedList<TKey, AcpHalBlock> index) where TKey : notnull
    {
        if (index.Count == index.Capacity)
        {
            if (index.Capacity > int.MaxValue / 2)
            {
                throw new OutOfMemoryException();
            }

            index.Capacity = index.Capacity == 0
                ? 16
                : index.Capacity * 2;
        }
    }

    private static void FreeCore(
        void* memory,
        bool releaseContext = false)
    {
        if (memory == null)
        {
            return;
        }

        lock (HeapGate)
        {
            if (!ByHost.TryGetValue(
                    key: (nuint)memory,
                    value: out var block)
                || block.ContextOwned != releaseContext)
            {
                return;
            }

            _ = ByHost.Remove(key: block.Host);

            _ = ByDevice.Remove(key: block.Device);
        }

        NativeMemory.AlignedFree(ptr: memory);
    }

    private static uint MapVirtualAddressCore(
        void* memory)
    {
        var address = (nuint)memory;

        lock (HeapGate)
        {
            var index = FloorIndex(
                index: ByHost,
                address: address);

            if (index < 0)
            {
                return 0;
            }

            var block = ByHost.GetValueAtIndex(index: index);
            var offset = address - block.Host;

            return offset < block.Size
                ? block.Device + (uint)offset
                : 0;
        }
    }

    private static void* MapApuAddressCore(
        uint address)
    {
        lock (HeapGate)
        {
            var index = FloorIndex(
                index: ByDevice,
                address: address);

            if (index < 0)
            {
                return null;
            }

            var block = ByDevice.GetValueAtIndex(index: index);
            var offset = address - block.Device;

            return offset < block.Size
                ? (void*)(block.Host + offset)
                : null;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Allocate(
        void** output,
        uint* deviceAddress,
        uint size,
        uint alignment,
        uint flags)
    {
        // Cache flags do not change host memory policy in this revision.
        return AllocateCore(
            output: output,
            deviceAddress: deviceAddress,
            size: size,
            alignment: alignment);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Free(
        void* memory)
    {
        FreeCore(memory: memory);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint MapVirtualAddress(
        void* memory)
    {
        return MapVirtualAddressCore(memory: memory);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void* MapApuAddress(
        uint address)
    {
        return MapApuAddressCore(address: address);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static byte IsVirtualAddressValid(
        void* memory,
        uint alignment)
    {
        // Rust bool / console ABI is a one-byte return, not Win32 BOOL.
        var address = MapVirtualAddressCore(memory: memory);

        return address != 0 && (alignment == 0 || address % alignment == 0)
            ? (byte)1
            : (byte)0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int AllocateShapeContexts(
        byte* description)
    {
        if (description == null)
        {
            return InvalidArgument;
        }

        lock (ContextGate)
        {
            if (_contextsAllocated)
            {
                return Failure;
            }

            // Packed ABI: six u32 counts, six x64 pointers, six u32 APU
            // addresses. The EQ/filter/PCM strides are provisional upstream
            // estimates, not verified hardware layouts. No DSP is executed.
            ReadOnlySpan<uint> strides = [32, 256, 256, 16, 64, 256];

            Span<nuint> hosts = stackalloc nuint[ContextCount];

            Span<uint> devices = stackalloc uint[ContextCount];

            hosts.Clear();

            devices.Clear();

            // Zero only the output area, keeping input counts intact.
            new Span<byte>(
                pointer: description + ContextHostOffset,
                length: ContextDescriptionBytes - ContextHostOffset).Clear();

            for (var index = 0; index < ContextCount; index++)
            {
                var count = Unsafe.ReadUnaligned<uint>(source: description + index * sizeof(uint));

                if (count == 0)
                {
                    continue;
                }

                var bytes = (ulong)count * strides[index: index];

                if (bytes > uint.MaxValue)
                {
                    FreeContexts(hosts: hosts);

                    return OutOfMemory;
                }

                var memory = (void*)null;
                var device = 0U;

                var result = AllocateCore(
                    output: &memory,
                    deviceAddress: &device,
                    size: (uint)bytes,
                    alignment: 256,
                    contextOwned: true);

                if (result < 0)
                {
                    FreeContexts(hosts: hosts);

                    return result;
                }

                hosts[index: index] = (nuint)memory;

                devices[index: index] = device;
            }

            for (var index = 0; index < ContextCount; index++)
            {
                Unsafe.WriteUnaligned(
                    destination: description + ContextHostOffset + index * sizeof(ulong),
                    value: (ulong)hosts[index: index]);

                Unsafe.WriteUnaligned(
                    destination: description + ContextDeviceOffset + index * sizeof(uint),
                    value: devices[index: index]);
            }

            hosts.CopyTo(destination: ContextHosts);

            _contextsAllocated = true;
        }

        Console.Error.WriteLine(
            value: "[audio] SHAPE context storage allocated (CPU only; no decoder or audio command processing).");

        return 0;
    }

    private static void FreeContexts(
        ReadOnlySpan<nuint> hosts)
    {
        foreach (var host in hosts)
        {
            FreeCore(
                memory: (void*)host,
                releaseContext: true);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int ReleaseShapeContexts()
    {
        lock (ContextGate)
        {
            if (!_contextsAllocated)
            {
                return Failure;
            }

            FreeContexts(hosts: ContextHosts);

            Array.Clear(array: ContextHosts);

            _contextsAllocated = false;
        }

        return 0;
    }
}
