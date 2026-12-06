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

    private static RecordedCommandState StateFor(nint self)
    {
        // D3D12 command lists require external synchronization while recording.
        if (!LiveObjects.TryGetValue(self, out var table) || (table != _listOld && table != _listNew) ||
            *(int*)(self + ListClosed) != 0)
        {
            Environment.FailFast("[graphics] Binding attempted on an invalid or closed command list.");
        }

        return CommandStates.GetOrAdd(self, static _ => new RecordedCommandState());
    }

    private static void ReleaseCommandState(nint self, bool recycleRectangleUploads = false)
    {
        if (!CommandStates.TryRemove(self, out var state))
        {
            return;
        }

        ReleaseRecordedCommandState(state, recycleRectangleUploads);
    }

    private static void ReleaseRecordedCommandState(RecordedCommandState state, bool recycleRectangleUploads)
    {
        var completedDrawSlices = 0;
        var checkDrawSlices = recycleRectangleUploads && state.RectangleUploadBuffers is { Count: > 0 };

        foreach (var boundary in state.MemoryBoundaries)
        {
            if (checkDrawSlices &&
                ((boundary.Rectangle is { } rectangle && WasCompletedRectangleSlice(rectangle)) ||
                 (boundary.Draw is { } draw && WasCompletedVertexFetchSlice(draw))))
            {
                completedDrawSlices++;
            }

            if (boundary.Host != 0)
            {
                _ = HostRelease(boundary.Host);
            }
        }

        var rectangleUploads = CanRecycleRectangleUploads(state, recycleRectangleUploads, completedDrawSlices)
            ? state.RectangleUploadBuffers
            : null;
        var uploadPool = rectangleUploads is null ? null : RectangleUploadPool;

        foreach (var hostReference in state.HostViews)
        {
            if (uploadPool is null || rectangleUploads is null
                                   || !rectangleUploads.TryGetValue(hostReference, out var buffer) ||
                                   !uploadPool.TryReturn(buffer))
            {
                _ = HostRelease(hostReference);
            }
        }

        foreach (var upload in state.Uploads)
        {
            NativeMemory.AlignedFree((void*)upload);
        }

        foreach (var value in state.Owned)
        {
            _ = Drop(value);
        }
    }

    private static RecordedRootState RootFor(RecordedCommandState state, bool compute)
    {
        return compute ? state.Compute : state.Graphics;
    }

    private static void BindPipelineCore(nint self, nint pipeline)
    {
        var state = StateFor(self);

        if (pipeline != 0 && !IsPipeline(pipeline))
        {
            Environment.FailFast("[graphics] Invalid console pipeline binding.");
        }

        state.RetainObject(pipeline);

        state.Pipeline = pipeline;

        TraceEntityMaskPipelineBinding(self, pipeline);
        TraceMaximumDepthPipelineBinding(self, pipeline);
        InspectBoundPipeline(pipeline);
        // Never forward a CPU-only console pipeline to the Windows D3D12 device.
    }

    private static void BindRootCore(nint self, nint root, bool compute)
    {
        var state = StateFor(self);

        if (root != 0 && !IsRootSignature(root))
        {
            Environment.FailFast("[graphics] Invalid console root signature binding.");
        }

        state.RetainObject(root);

        var binding = RootFor(state, compute);

        if (binding.Signature == root)
        {
            return;
        }

        binding.ClearArguments();

        binding.Signature = root;
    }

    private static void BindTableCore(nint self, uint slot, ulong handle, bool compute)
    {
        if (slot >= RecordedRootState.MaximumParameters)
        {
            Environment.FailFast("[graphics] Root descriptor table index exceeds supported limit.");
        }

        RootFor(StateFor(self), compute).Tables[slot] = handle;
    }

    private static void BindConstantsCore(nint self, uint slot, uint count, uint* values, uint offset, bool compute)
    {
        if (slot >= RecordedRootState.MaximumParameters || offset > RecordedRootState.MaximumConstantWords ||
            count > RecordedRootState.MaximumConstantWords - offset ||
            (count != 0 && values == null))
        {
            Environment.FailFast("[graphics] Invalid root constants range.");
        }

        if (count == 0)
        {
            return;
        }

        var binding = RootFor(StateFor(self), compute);

        binding.SetConstants(slot, (int)offset, new ReadOnlySpan<uint>(values, (int)count));
    }

    private static void BindViewCore(nint self, uint slot, ulong address, bool compute, uint kind)
    {
        if (slot >= RecordedRootState.MaximumParameters)
        {
            Environment.FailFast("[graphics] Root view index exceeds supported limit.");
        }

        RootFor(StateFor(self), compute).Views[slot] = (kind, address);
    }

    private static void BindDescriptorHeapsCore(nint self, ReadOnlySpan<nint> heaps)
    {
        var state = StateFor(self);

        if (heaps.SequenceEqual(state.Heaps))
        {
            return;
        }

        foreach (var heap in heaps)
        {
            if (!IsDescriptorHeap(heap))
            {
                Environment.FailFast("[graphics] Invalid shader descriptor heap.");
            }

            state.RetainObject(heap);
        }

        state.Graphics.Tables.Clear();
        state.Compute.Tables.Clear();
        state.Heaps = heaps.ToArray();
    }

    private static void BindIndexBufferCore(nint self, RecordedBufferView? buffer)
    {
        StateFor(self).Index = buffer;
    }

    private static void BindVertexBuffersCore(nint self, uint firstSlot, uint count,
        ReadOnlySpan<RecordedBufferView> views)
    {
        var vertices = StateFor(self).Vertices;

        if (views.IsEmpty)
        {
            for (var index = 0U; index < count; index++)
            {
                _ = vertices.Remove(firstSlot + index);
            }

            return;
        }

        for (var index = 0; index < views.Length; index++)
        {
            vertices[firstSlot + (uint)index] = views[index];
        }
    }

    private static void BindRenderTargetsCore(nint self, int count, ReadOnlySpan<ulong> handles,
        bool contiguous, ulong? depth)
    {
        var state = StateFor(self);
        var targets = count == 0 ? Array.Empty<ulong>() : new ulong[count];

        if (contiguous && count > 0)
        {
            const uint renderTargetHeapKind = 2;
            var first = handles[0];
            var stride = (ulong)DescriptorStride(renderTargetHeapKind);
            var lastOffset = (ulong)(count - 1) * stride;

            if (first > ulong.MaxValue - lastOffset)
            {
                Environment.FailFast("[graphics] Render target handle overflow.");
            }

            for (var index = 0; index < targets.Length; index++)
            {
                targets[index] = first + (ulong)index * stride;
            }
        }
        else
        {
            handles.CopyTo(targets);
        }

        state.Targets = targets;
        state.Depth = depth;

        if (Host(self) == 0)
        {
            return;
        }

        const uint renderTargetDescriptorKind = 20;
        const uint depthStencilDescriptorKind = 21;

        foreach (var target in targets)
        {
            RetainBoundTarget(state, target, renderTargetDescriptorKind);
        }

        if (depth is { } depthHandle)
        {
            RetainBoundTarget(state, depthHandle, depthStencilDescriptorKind);
        }
    }
}
