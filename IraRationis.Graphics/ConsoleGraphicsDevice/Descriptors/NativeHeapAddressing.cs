// /*
//  * @file NativeHeapAddressing.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Descriptors\NativeHeapAddressing.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using IraRationis.Graphics.Descriptors.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    // Native descriptor indices are coordinates in the actual bound console heaps,
    // not host descriptor handles and not offsets in a serialized Windows root.
    private static bool TryNativeHeapAddress(
        ReadOnlySpan<nint> heaps,
        uint kind,
        uint index,
        out ulong address)
    {
        address = 0;
        var found = false;

        foreach (var value in heaps)
        {
            if (!IsDescriptorHeap(value: value))
            {
                return false;
            }

            var heap = (DescriptorHeapObject*)value;

            if (heap->Description.Kind != kind)
            {
                continue;
            }

            var stride = DescriptorStride(kind: kind);

            if (found
                || !TryComputeNativeHeapAddress(
                    start: heap->Start,
                    count: heap->Description.Count,
                    stride: stride,
                    index: index,
                    address: out address))
            {
                return false;
            }

            found = true;
        }

        return found;
    }

    private static bool TryComputeNativeHeapAddress(
        ulong start,
        uint count,
        uint stride,
        uint index,
        out ulong address)
    {
        address = 0;

        if (start == 0
            || stride == 0
            || index >= count
            || (ulong)index * stride > ulong.MaxValue - start
            || stride > ulong.MaxValue - start - (ulong)index * stride)
        {
            return false;
        }

        address = start + (ulong)index * stride;

        return true;
    }

    private static void VerifyNativeHeapArithmetic()
    {
        if (!TryComputeNativeHeapAddress(
                start: 0x1000,
                count: 128,
                stride: 16,
                index: 127,
                address: out var address)
            || address != 0x17F0
            || TryComputeNativeHeapAddress(
                start: 0x1000,
                count: 128,
                stride: 16,
                index: 128,
                address: out var _)
            || TryComputeNativeHeapAddress(
                start: ulong.MaxValue - 15,
                count: 1,
                stride: 32,
                index: 0,
                address: out var _)
            || TryComputeNativeHeapAddress(
                start: 0,
                count: 128,
                stride: 32,
                index: 0,
                address: out var _)
            || !TryComputeNativeHeapAddress(
                start: 0x1000,
                count: 1245184,
                stride: 32,
                index: 1,
                address: out address)
            || address != 0x1020)
        {
            throw new InvalidOperationException(message: "Native descriptor index extent contract failed.");
        }
    }

    private static bool TryReadNativeSampler(
        ReadOnlySpan<nint> heaps,
        uint index,
        out D3D12_SAMPLER_DESC sampler,
        out ulong handle,
        out DescriptorToken token)
    {
        sampler = default(D3D12_SAMPLER_DESC);
        token = default(DescriptorToken);

        if (!TryNativeHeapAddress(
                heaps: heaps,
                kind: 1,
                index: index,
                address: out handle)
            || !TryReadMappingRecord(
                address: handle,
                result: out token)
            || token.Tag != DescriptorTag
            || token.Kind is not (22 or 61))
        {
            return false;
        }

        lock (DescriptorGate)
        {
            return DescriptorRecords.TryGetValue(
                    key: token.Id,
                    value: out var record)
                && record.Kind == token.Kind
                && TryTranslateUiSampler(
                    record: record,
                    sampler: out sampler);
        }
    }
}
