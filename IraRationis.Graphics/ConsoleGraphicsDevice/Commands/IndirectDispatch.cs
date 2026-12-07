// /*
//  * @file IndirectDispatch.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Commands\IndirectDispatch.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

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
    private static bool TryRecordIndirectDispatch(
        nint list,
        nint signature,
        uint max,
        nint arguments,
        ulong offset,
        nint count,
        ulong countOffset)
    {
        // A bounded batch is admitted only for the existing proved compute kernels.
        // The live count and all argument packets are snapshotted after the producer fence.
        if (max == 0
            || max > MaximumIndirectDispatchPackets
            || (count == 0 && countOffset != 0)
            || !IsCommandSignature(value: signature))
        {
            return false;
        }

        var layout = (CommandSignatureObject*)signature;

        if (layout->Count != 1
            || layout->Stride < IndirectDispatchSource.Bytes
            || layout->Stride % sizeof(uint) != 0
            || layout->Root != 0
            || layout->Nodes != 0
            || *(D3D12_INDIRECT_ARGUMENT_TYPE*)(layout + 1)
            != D3D12_INDIRECT_ARGUMENT_TYPE.D3D12_INDIRECT_ARGUMENT_TYPE_DISPATCH)
        {
            return false;
        }

        var state = StateFor(self: list);
        ComputePipelineState? pipeline;

        lock (PipelineGate)
        {
            _ = ComputePipelines.TryGetValue(
                key: state.Pipeline,
                value: out pipeline);
        }

        var extent = max == 1
            ? layout->Stride
            : (ulong)(max - 1) * layout->Stride + IndirectDispatchSource.Bytes;

        if (pipeline is null
            || extent > uint.MaxValue
            || !TryResolveIndirectDispatchSource(
                value: arguments,
                offset: offset,
                bytes: (uint)extent,
                source: out var source))
        {
            return false;
        }

        if (max > 1)
        {
            source = source with { MaximumCount = max, Stride = layout->Stride };
        }

        if (count != 0)
        {
            if (!TryResolveIndirectDispatchSource(
                    value: count,
                    offset: countOffset,
                    bytes: sizeof(uint),
                    source: out var countView))
            {
                return false;
            }

            source = source with
            {
                CountSource = new IndirectDispatchCountSource(
                    Resource: countView.Resource,
                    Generation: countView.Generation,
                    Offset: countView.Offset,
                    Address: countView.Address)
            };
        }

        if (HeapRelocationProgram.IsSupportedContainer(hash: pipeline.Hash))
        {
            return TryRecordHeapRelocation(
                list: list,
                state: state,
                pipeline: pipeline,
                groupsX: 0,
                groupsY: 1,
                groupsZ: 1,
                flags: 0,
                indirect: source);
        }

        return TryRecordNativeBufferStore(
            list: list,
            state: state,
            pipeline: pipeline,
            groupsX: 0,
            groupsY: 1,
            groupsZ: 1,
            flags: 0,
            recognized: out var _,
            indirect: source);
    }

    private static bool TryResolveIndirectDispatchSource(
        nint value,
        ulong offset,
        uint bytes,
        out IndirectDispatchSource source)
    {
        source = default(IndirectDispatchSource);

        if (offset % sizeof(uint) != 0
            || !BufferAddress(
                value: value,
                offset: offset,
                bytes: bytes,
                address: out var address)
            || address > (ulong)nint.MaxValue - bytes
            || address % sizeof(uint) != 0
            || !DescriptorRange(
                address: address,
                size: bytes,
                writable: false))
        {
            return false;
        }

        var resource = (ResourceObject*)value;

        if (resource->Description.Layout != (uint)D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_ROW_MAJOR
            || resource->HostWriterQueue != 0)
        {
            return false;
        }

        source = new IndirectDispatchSource(
            Resource: value,
            Generation: resource->Generation,
            Offset: offset,
            Address: address);

        return true;
    }

    private static uint ReadRelocationGroupCount(
        HeapRelocationBoundary operation)
    {
        if (operation.Indirect is not { } source)
        {
            return operation.DirectGroupCount;
        }

        Span<uint> dimensions = stackalloc uint[IndirectDispatchSource.Bytes / sizeof(uint)];

        if (!TryReadIndirectDispatchPacket(
                source: source,
                dimensions: dimensions,
                reason: out var reason))
        {
            throw new InvalidOperationException(message: $"Indirect dispatch argument snapshot refused: {reason}.");
        }

        if (dimensions.Contains(value: 0U))
        {
            return 0;
        }

        if (dimensions[index: 1] != 1 || dimensions[index: 2] != 1)
        {
            throw new InvalidDataException(
                message:
                $"Heap relocation requires a one-dimensional dispatch. Read {dimensions[index: 0]}x{dimensions[index: 1]}x{dimensions[index: 2]}.");
        }

        return dimensions[index: 0];
    }

    private static bool TryReadIndirectDispatchPacket(
        in IndirectDispatchSource source,
        Span<uint> dimensions,
        out string reason)
    {
        var packet = MemoryMarshal.AsBytes(span: dimensions);

        if (packet.Length != IndirectDispatchSource.Bytes)
        {
            reason = "invalid indirect dispatch packet extent";

            return false;
        }

        lock (HostResourceGate)
        {
            if (source.CountSource is { } count)
            {
                if (!TryResolveIndirectDispatchSource(
                        value: count.Resource,
                        offset: count.Offset,
                        bytes: sizeof(uint),
                        source: out var countView)
                    || countView.Generation != count.Generation
                    || countView.Address != count.Address)
                {
                    reason = "indirect dispatch count resource or generation changed before submission";

                    return false;
                }

                Span<uint> countWord = stackalloc uint[1];

                if (!TryReadCpuShaderInput(
                        address: count.Address,
                        destination: MemoryMarshal.AsBytes(span: countWord),
                        reason: out reason))
                {
                    return false;
                }

                // The maximum is one. Zero suppresses the packet without reading it.
                // Any nonzero count clamps to one; never fabricate GPU-produced data.
                if (countWord[index: 0] == 0)
                {
                    dimensions.Clear();
                    reason = string.Empty;

                    return true;
                }
            }

            if (!TryResolveIndirectDispatchSource(
                    value: source.Resource,
                    offset: source.Offset,
                    bytes: IndirectDispatchSource.Bytes,
                    source: out var current)
                || current != source with { CountSource = null })
            {
                reason = "indirect dispatch argument resource or generation changed before submission";

                return false;
            }

            return TryReadCpuShaderInput(
                address: source.Address,
                destination: packet,
                reason: out reason);
        }
    }
}
