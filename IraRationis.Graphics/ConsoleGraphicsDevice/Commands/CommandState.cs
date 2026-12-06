// /*
//  * @file CommandState.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Commands\CommandState.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file CommandState.cs
 * @description Records and owns the state of a guest graphics command list.
 * @author Damon William
 * @date 2026-12-04
 * @details Keeps root arguments and resource references alive for deferred command submission until reset or release.
 */

using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const uint MaximumVertexViews = 32;

    private static readonly ConcurrentDictionary<nint, RecordedCommandState> CommandStates = new();

    private static RecordedCommandState StateFor(
        nint self)
    {
        // D3D12 command lists require external synchronization while recording.
        if (!LiveObjects.TryGetValue(
                key: self,
                value: out var table)
            || (table != _listOld && table != _listNew)
            || *(int*)(self + ListClosed) != 0)
        {
            Environment.FailFast(message: "[graphics] Binding attempted on an invalid or closed command list.");
        }

        return CommandStates.GetOrAdd(
            key: self,
            valueFactory: static _ => new RecordedCommandState());
    }

    private static void ReleaseCommandState(
        nint self,
        bool recycleRectangleUploads = false)
    {
        if (!CommandStates.TryRemove(
                key: self,
                value: out var state))
        {
            return;
        }

        ReleaseRecordedCommandState(
            state: state,
            recycleRectangleUploads: recycleRectangleUploads);
    }

    private static void ReleaseRecordedCommandState(
        RecordedCommandState state,
        bool recycleRectangleUploads)
    {
        var completedDrawSlices = 0;
        var checkDrawSlices = recycleRectangleUploads && state.RectangleUploadBuffers is { Count: > 0 };

        foreach (var boundary in state.MemoryBoundaries)
        {
            if (checkDrawSlices
                && ((boundary.Rectangle is { } rectangle && WasCompletedRectangleSlice(rectangle: rectangle))
                    || (boundary.Draw is { } draw && WasCompletedVertexFetchSlice(draw: draw))))
            {
                completedDrawSlices++;
            }

            if (boundary.Host != 0)
            {
                _ = HostRelease(value: boundary.Host);
            }
        }

        var rectangleUploads = CanRecycleRectangleUploads(
            state: state,
            reset: recycleRectangleUploads,
            completedSlices: completedDrawSlices)
            ? state.RectangleUploadBuffers
            : null;

        var uploadPool = rectangleUploads is null
            ? null
            : RectangleUploadPool;

        foreach (var hostReference in state.HostViews)
        {
            if (uploadPool is null
                || rectangleUploads is null
                || !rectangleUploads.TryGetValue(
                    key: hostReference,
                    value: out var buffer)
                || !uploadPool.TryReturn(buffer: buffer))
            {
                _ = HostRelease(value: hostReference);
            }
        }

        foreach (var upload in state.Uploads)
        {
            NativeMemory.AlignedFree(ptr: (void*)upload);
        }

        foreach (var value in state.Owned)
        {
            _ = Drop(value: value);
        }
    }

    private static RecordedRootState RootFor(
        RecordedCommandState state,
        bool compute)
    {
        return compute
            ? state.Compute
            : state.Graphics;
    }

    private static void BindPipelineCore(
        nint self,
        nint pipeline)
    {
        var state = StateFor(self: self);

        if (pipeline != 0 && !IsPipeline(value: pipeline))
        {
            Environment.FailFast(message: "[graphics] Invalid console pipeline binding.");
        }

        state.RetainObject(value: pipeline);

        state.Pipeline = pipeline;

        TraceEntityMaskPipelineBinding(
            self: self,
            pipeline: pipeline);

        TraceMaximumDepthPipelineBinding(
            self: self,
            pipeline: pipeline);

        InspectBoundPipeline(pipeline: pipeline);

        // Never forward a CPU-only console pipeline to the Windows D3D12 device.
    }

    private static void BindRootCore(
        nint self,
        nint root,
        bool compute)
    {
        var state = StateFor(self: self);

        if (root != 0 && !IsRootSignature(value: root))
        {
            Environment.FailFast(message: "[graphics] Invalid console root signature binding.");
        }

        state.RetainObject(value: root);

        var binding = RootFor(
            state: state,
            compute: compute);

        if (binding.Signature == root)
        {
            return;
        }

        binding.ClearArguments();

        binding.Signature = root;
    }

    private static void BindTableCore(
        nint self,
        uint slot,
        ulong handle,
        bool compute)
    {
        if (slot >= RecordedRootState.MaximumParameters)
        {
            Environment.FailFast(message: "[graphics] Root descriptor table index exceeds supported limit.");
        }

        RootFor(
                state: StateFor(self: self),
                compute: compute)
            .Tables[key: slot] = handle;
    }

    private static void BindConstantsCore(
        nint self,
        uint slot,
        uint count,
        uint* values,
        uint offset,
        bool compute)
    {
        if (slot >= RecordedRootState.MaximumParameters
            || offset > RecordedRootState.MaximumConstantWords
            || count > RecordedRootState.MaximumConstantWords - offset
            || (count != 0 && values == null))
        {
            Environment.FailFast(message: "[graphics] Invalid root constants range.");
        }

        if (count == 0)
        {
            return;
        }

        var binding = RootFor(
            state: StateFor(self: self),
            compute: compute);

        binding.SetConstants(
            slot: slot,
            offset: (int)offset,
            values: new ReadOnlySpan<uint>(
                pointer: values,
                length: (int)count));
    }

    private static void BindViewCore(
        nint self,
        uint slot,
        ulong address,
        bool compute,
        uint kind)
    {
        if (slot >= RecordedRootState.MaximumParameters)
        {
            Environment.FailFast(message: "[graphics] Root view index exceeds supported limit.");
        }

        RootFor(
                state: StateFor(self: self),
                compute: compute)
            .Views[key: slot] = (kind, address);
    }

    private static void BindDescriptorHeapsCore(
        nint self,
        ReadOnlySpan<nint> heaps)
    {
        var state = StateFor(self: self);

        if (heaps.SequenceEqual(other: state.Heaps))
        {
            return;
        }

        foreach (var heap in heaps)
        {
            if (!IsDescriptorHeap(value: heap))
            {
                Environment.FailFast(message: "[graphics] Invalid shader descriptor heap.");
            }

            state.RetainObject(value: heap);
        }

        state.Graphics.Tables.Clear();
        state.Compute.Tables.Clear();
        state.Heaps = heaps.ToArray();
    }

    private static void BindIndexBufferCore(
        nint self,
        RecordedBufferView? buffer)
    {
        StateFor(self: self)
            .Index = buffer;
    }

    private static void BindVertexBuffersCore(
        nint self,
        uint firstSlot,
        uint count,
        ReadOnlySpan<RecordedBufferView> views)
    {
        var vertices = StateFor(self: self)
            .Vertices;

        if (views.IsEmpty)
        {
            for (var index = 0U; index < count; index++)
            {
                _ = vertices.Remove(key: firstSlot + index);
            }

            return;
        }

        for (var index = 0; index < views.Length; index++)
        {
            vertices[key: firstSlot + (uint)index] = views[index: index];
        }
    }

    private static void BindRenderTargetsCore(
        nint self,
        int count,
        ReadOnlySpan<ulong> handles,
        bool contiguous,
        ulong? depth)
    {
        var state = StateFor(self: self);

        var targets = count == 0
            ? Array.Empty<ulong>()
            : new ulong[count];

        if (contiguous && count > 0)
        {
            const uint renderTargetHeapKind = 2;
            var first = handles[index: 0];
            var stride = (ulong)DescriptorStride(kind: renderTargetHeapKind);
            var lastOffset = (ulong)(count - 1) * stride;

            if (first > ulong.MaxValue - lastOffset)
            {
                Environment.FailFast(message: "[graphics] Render target handle overflow.");
            }

            for (var index = 0; index < targets.Length; index++)
            {
                targets[index] = first + (ulong)index * stride;
            }
        }
        else
        {
            handles.CopyTo(destination: targets);
        }

        state.Targets = targets;
        state.Depth = depth;

        if (Host(value: self) == 0)
        {
            return;
        }

        const uint renderTargetDescriptorKind = 20;
        const uint depthStencilDescriptorKind = 21;

        foreach (var target in targets)
        {
            RetainBoundTarget(
                state: state,
                handle: target,
                kind: renderTargetDescriptorKind);
        }

        if (depth is { } depthHandle)
        {
            RetainBoundTarget(
                state: state,
                handle: depthHandle,
                kind: depthStencilDescriptorKind);
        }
    }
}
