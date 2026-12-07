using System.Runtime.InteropServices;
using IraRationis.Graphics.Commands.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    // Work and storage are bounded by the admitted packet count. The guest's count
    // is sampled exactly once at execution, after all prior producers complete.
    private const uint MaximumIndirectDispatchPackets = 1024;

    private static uint[] ReadIndirectDispatchBatch(
        in IndirectDispatchSource source)
    {
        if (source.MaximumCount is < 2 or > MaximumIndirectDispatchPackets
            || source.Stride < IndirectDispatchSource.Bytes
            || source.Stride % sizeof(uint) != 0)
        {
            throw new InvalidOperationException(message: "Invalid indirect batch layout.");
        }

        lock (HostResourceGate)
        {
            var count = source.MaximumCount;

            if (source.CountSource is { } countSource)
            {
                if (!TryResolveIndirectDispatchSource(
                        value: countSource.Resource,
                        offset: countSource.Offset,
                        bytes: sizeof(uint),
                        source: out var currentCount)
                    || currentCount.Generation != countSource.Generation
                    || currentCount.Address != countSource.Address)
                {
                    throw new InvalidOperationException(message: "Indirect batch count authority changed.");
                }

                Span<uint> value = stackalloc uint[1];

                if (!TryReadCpuShaderInput(
                        address: countSource.Address,
                        destination: MemoryMarshal.AsBytes(span: value),
                        reason: out var reason))
                {
                    throw new InvalidOperationException(message: $"Indirect batch count read refused: {reason}.");
                }

                count = Math.Min(
                    val1: count,
                    val2: value[index: 0]);
            }

            if (count == 0)
            {
                return [];
            }

            var extent = (ulong)(count - 1) * source.Stride + IndirectDispatchSource.Bytes;

            if (extent > uint.MaxValue
                || !TryResolveIndirectDispatchSource(
                    value: source.Resource,
                    offset: source.Offset,
                    bytes: (uint)extent,
                    source: out var current)
                || current.Generation != source.Generation
                || current.Address != source.Address)
            {
                throw new InvalidOperationException(message: "Indirect batch argument authority changed.");
            }

            // 12 KiB maximum; no per-packet allocations or per-packet fences.
            var packets = new uint[checked((int)count * 3)];

            for (var index = 0U; index < count; index++)
            {
                var offset = (ulong)index * source.Stride;

                if (!TryReadCpuShaderInput(
                        address: checked(source.Address + offset),
                        destination: MemoryMarshal.AsBytes(
                            span: packets.AsSpan(
                                start: (int)index * 3,
                                length: 3)),
                        reason: out var reason))
                {
                    throw new InvalidOperationException(message: $"Indirect batch packet {index} refused: {reason}.");
                }
            }

            return packets;
        }
    }
}
