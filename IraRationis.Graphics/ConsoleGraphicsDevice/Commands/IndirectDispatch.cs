/*
 * @file IndirectDispatch.cs
 * @description Resolves supported indirect dispatch packets against CPU-backed argument resources.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Runtime.InteropServices;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Compute;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static bool TryRecordIndirectDispatch(nint list, nint signature, uint max, nint arguments, ulong offset,
        nint count, ulong countOffset)
    {
        // Single-dispatch execution is admitted for independently proved kernels.
        // A count buffer can suppress the dispatch but cannot expand it.
        if (max != 1 || (count == 0 && countOffset != 0) || !IsCommandSignature(signature))
        {
            return false;
        }

        var layout = (CommandSignatureObject*)signature;

        if (layout->Count != 1 || layout->Stride < IndirectDispatchSource.Bytes ||
            layout->Stride % sizeof(uint) != 0 || layout->Root != 0 || layout->Nodes != 0 ||
            *(D3D12_INDIRECT_ARGUMENT_TYPE*)(layout + 1)
            != D3D12_INDIRECT_ARGUMENT_TYPE.D3D12_INDIRECT_ARGUMENT_TYPE_DISPATCH)
        {
            return false;
        }

        var state = StateFor(list);
        ComputePipelineState? pipeline;

        lock (PipelineGate)
        {
            _ = ComputePipelines.TryGetValue(state.Pipeline, out pipeline);
        }

        if (pipeline is null ||
            !TryResolveIndirectDispatchSource(arguments, offset, layout->Stride, out var source))
        {
            return false;
        }

        if (count != 0)
        {
            if (!TryResolveIndirectDispatchSource(count, countOffset, sizeof(uint), out var countView))
            {
                return false;
            }

            source = source with
            {
                CountSource = new IndirectDispatchCountSource(countView.Resource, countView.Generation,
                    countView.Offset, countView.Address)
            };
        }

        if (HeapRelocationProgram.IsSupportedContainer(pipeline.Hash))
        {
            return TryRecordHeapRelocation(list, state, pipeline, 0, 1, 1, 0, source);
        }

        return TryRecordNativeBufferStore(list, state, pipeline, 0, 1, 1, 0, out _, source);
    }

    private static bool TryResolveIndirectDispatchSource(nint value, ulong offset, uint bytes,
        out IndirectDispatchSource source)
    {
        source = default;

        if (offset % sizeof(uint) != 0 || !BufferAddress(value, offset, bytes, out var address) ||
            address > (ulong)nint.MaxValue - bytes || address % sizeof(uint) != 0 ||
            !DescriptorRange(address, bytes, false))
        {
            return false;
        }

        var resource = (ResourceObject*)value;

        if (resource->Description.Layout != (uint)D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_ROW_MAJOR ||
            resource->HostWriterQueue != 0)
        {
            return false;
        }

        source = new IndirectDispatchSource(value, resource->Generation, offset, address);

        return true;
    }

    private static uint ReadRelocationGroupCount(HeapRelocationBoundary operation)
    {
        if (operation.Indirect is not { } source)
        {
            return operation.DirectGroupCount;
        }

        Span<uint> dimensions = stackalloc uint[IndirectDispatchSource.Bytes / sizeof(uint)];

        if (!TryReadIndirectDispatchPacket(source, dimensions, out var reason))
        {
            throw new InvalidOperationException($"Indirect dispatch argument snapshot refused: {reason}.");
        }

        if (dimensions.Contains(0U))
        {
            return 0;
        }

        if (dimensions[1] != 1 || dimensions[2] != 1)
        {
            throw new InvalidDataException(
                $"Heap relocation requires a one-dimensional dispatch. Read {dimensions[0]}x{dimensions[1]}x{dimensions[2]}.");
        }

        return dimensions[0];
    }

    private static bool TryReadIndirectDispatchPacket(in IndirectDispatchSource source, Span<uint> dimensions,
        out string reason)
    {
        var packet = MemoryMarshal.AsBytes(dimensions);

        if (packet.Length != IndirectDispatchSource.Bytes)
        {
            reason = "invalid indirect dispatch packet extent";

            return false;
        }

        lock (HostResourceGate)
        {
            if (source.CountSource is { } count)
            {
                if (!TryResolveIndirectDispatchSource(count.Resource, count.Offset, sizeof(uint), out var countView) ||
                    countView.Generation != count.Generation || countView.Address != count.Address)
                {
                    reason = "indirect dispatch count resource or generation changed before submission";

                    return false;
                }

                Span<uint> countWord = stackalloc uint[1];

                if (!TryReadCpuShaderInput(count.Address, MemoryMarshal.AsBytes(countWord), out reason))
                {
                    return false;
                }

                // The maximum is one. Zero suppresses the packet without reading it.
                // Any nonzero count clamps to one; never fabricate GPU-produced data.
                if (countWord[0] == 0)
                {
                    dimensions.Clear();
                    reason = string.Empty;

                    return true;
                }
            }

            if (!TryResolveIndirectDispatchSource(source.Resource, source.Offset, IndirectDispatchSource.Bytes,
                    out var current) || current != (source with { CountSource = null }))
            {
                reason = "indirect dispatch argument resource or generation changed before submission";

                return false;
            }

            return TryReadCpuShaderInput(source.Address, packet, out reason);
        }
    }
}
