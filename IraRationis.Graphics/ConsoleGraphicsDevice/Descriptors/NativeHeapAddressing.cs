// SPDX-License-Identifier: GPL-3.0-or-later

using IraRationis.Graphics.Descriptors.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    // Native descriptor indices are coordinates in the actual bound console heaps,
    // not host descriptor handles and not offsets in a serialized Windows root.
    private static bool TryNativeHeapAddress(ReadOnlySpan<nint> heaps, uint kind, uint index, out ulong address)
    {
        address = 0;
        var found = false;

        foreach (var value in heaps)
        {
            if (!IsDescriptorHeap(value))
            {
                return false;
            }

            var heap = (DescriptorHeapObject*)value;

            if (heap->Description.Kind != kind)
            {
                continue;
            }

            var stride = DescriptorStride(kind);

            if (found || !TryComputeNativeHeapAddress(heap->Start, heap->Description.Count, stride, index, out address))
            {
                return false;
            }

            found = true;
        }

        return found;
    }

    private static bool TryComputeNativeHeapAddress(ulong start, uint count, uint stride, uint index, out ulong address)
    {
        address = 0;

        if (start == 0 || stride == 0 || index >= count || (ulong)index * stride > ulong.MaxValue - start ||
            stride > ulong.MaxValue - start - (ulong)index * stride)
        {
            return false;
        }

        address = start + (ulong)index * stride;

        return true;
    }

    private static void VerifyNativeHeapArithmetic()
    {
        if (!TryComputeNativeHeapAddress(0x1000, 128, 16, 127, out var address) || address != 0x17F0 ||
            TryComputeNativeHeapAddress(0x1000, 128, 16, 128, out _) ||
            TryComputeNativeHeapAddress(ulong.MaxValue - 15, 1, 32, 0, out _) ||
            TryComputeNativeHeapAddress(0, 128, 32, 0, out _) ||
            !TryComputeNativeHeapAddress(0x1000, 1245184, 32, 1, out address) || address != 0x1020)
        {
            throw new InvalidOperationException("Native descriptor index extent contract failed.");
        }
    }

    private static bool TryReadNativeSampler(ReadOnlySpan<nint> heaps, uint index,
        out D3D12_SAMPLER_DESC sampler, out ulong handle, out DescriptorToken token)
    {
        sampler = default;
        token = default;

        if (!TryNativeHeapAddress(heaps, 1, index, out handle) ||
            !TryReadMappingRecord(handle, out token) || token.Tag != DescriptorTag || token.Kind is not (22 or 61))
        {
            return false;
        }

        lock (DescriptorGate)
        {
            return DescriptorRecords.TryGetValue(token.Id, out var record) && record.Kind == token.Kind &&
                   TryTranslateUiSampler(record, out sampler);
        }
    }
}
