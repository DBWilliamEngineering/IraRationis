// /*
//  * @file UtilityContext.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Commands\UtilityContext.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Diagnostics.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Synchronization;
using TerraFX.Interop.DirectX;
using GraphicsDevice = IraRationis.Graphics.ConsoleGraphicsDevice.ConsoleGraphicsDevice;

namespace IraRationis.Graphics.Commands;

internal sealed unsafe class UtilityContext : IDisposable
{
    internal readonly uint DescriptorCount;

    internal readonly nint Device;

    internal readonly int Owner = Environment.CurrentManagedThreadId;

    internal readonly ulong UploadBytes;

    internal readonly bool Versioned;

    private readonly VersionedUploadBuffer? _versions;

    internal nint Allocator;

    internal nint Heap;

    internal nint List;

    internal nint Upload;

    private bool _completed;

    private bool _prepared;

    private bool _returned;

    private VersionedUploadBufferSnapshot? _snapshot;

    private bool _submitted;

    internal UtilityContext(
        nint device,
        ulong uploadBytes,
        uint descriptorCount,
        bool versioned)
    {
        Device = device;
        UploadBytes = uploadBytes;
        DescriptorCount = descriptorCount;
        Versioned = versioned;

        if (versioned)
        {
            _versions = new VersionedUploadBuffer(length: checked((int)uploadBytes));
        }

        try
        {
            GraphicsDevice.CreateUtilityCommandList(
                allocator: out Allocator,
                list: out List);

            if (uploadBytes != 0)
            {
                var upload = nint.Zero;

                var resultCode = GraphicsDevice.CreateHostResource(
                    description: GraphicsDevice.HostBufferDescription(bytes: uploadBytes),
                    heapKind: 2,
                    state: GraphicsDevice.GenericRead,
                    output: &upload);

                Upload = upload;

                GraphicsDevice.CheckHostResult(
                    resultCode: resultCode,
                    operation: "R53 utility upload allocation");

                GraphicsDevice.RequireHostObject(
                    value: Upload,
                    name: "R53 utility upload");
            }

            if (descriptorCount != 0)
            {
                var description = new DescriptorHeapDescription { Kind = 0, Count = descriptorCount, Flags = 1 };
                var iid = GraphicsDevice.DescriptorHeapId;
                var heap = nint.Zero;

                var create = (delegate* unmanaged[Stdcall]<nint, DescriptorHeapDescription*, Guid*, nint*, int>)
                    GraphicsDevice.Slot(
                        value: device,
                        index: 14);

                var resultCode = create(
                    device,
                    &description,
                    &iid,
                    &heap);

                Heap = heap;

                GraphicsDevice.CheckHostResult(
                    resultCode: resultCode,
                    operation: "R53 utility descriptor heap");

                GraphicsDevice.RequireHostObject(
                    value: Heap,
                    name: "R53 utility descriptor heap");
            }
        }
        catch
        {
            Destroy();

            throw;
        }
    }

    internal int LastUploadBytes
    {
        get;

        private set;
    }

    public void Dispose()
    {
        if (_returned)
        {
            return;
        }

        if (_submitted && !_completed)
        {
            Environment.FailFast(message: "R53 attempted to retire an in-flight utility context.");
        }

        _returned = true;

        if (_completed && _snapshot is null)
        {
            GraphicsDevice.ReturnUtilityContext(context: this);

            return;
        }

        // Aborted recording is discarded, never pooled. Its upload state and
        // native descriptors may contain partially prepared data.
        Destroy();
    }

    internal void Reset()
    {
        if (!_completed || _snapshot is not null)
        {
            throw new InvalidOperationException(message: "R53 utility context is not retired.");
        }

        _completed = false;
        _submitted = false;

        GraphicsDevice.CheckHostResult(
            resultCode: ((ID3D12CommandAllocator*)Allocator)->Reset(),
            operation: "R53 utility allocator reset");

        GraphicsDevice.CheckHostResult(
            resultCode: ((ID3D12GraphicsCommandList*)List)->Reset(
                pAllocator: (ID3D12CommandAllocator*)Allocator,
                pInitialState: null),
            operation: "R53 utility list reset");

        _returned = false;
        _prepared = false;
    }

    // Compare explicitly owned snapshots, not raw guest pointers. Never read mapped
    // write-combined upload memory. Split writes to keep unchanged blocks clean.
    internal void PrepareVersionedUpload(
        ReadOnlySpan<byte> data)
    {
        if (_versions is null || _prepared || _submitted || _returned || (ulong)data.Length != UploadBytes)
        {
            throw new InvalidOperationException(message: "R53 invalid versioned upload preparation.");
        }

        const int blockBytes = 256;

        for (var offset = 0; offset < data.Length; offset += blockBytes)
        {
            var count = Math.Min(
                val1: blockBytes,
                val2: data.Length - offset);

            _versions.Write(
                offset: offset,
                source: data.Slice(
                    start: offset,
                    length: count));
        }

        _snapshot = _versions.Capture();
        _prepared = true;
        LastUploadBytes = 0;

        if (_snapshot is not { } snapshot)
        {
            Interlocked.Increment(location: ref GraphicsDevice.UtilityUploadSkipped);

            return;
        }

        var noRead = default(HostRange);
        var mapped = (void*)null;

        var map = (delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)GraphicsDevice.Slot(
            value: Upload,
            index: 8);

        var unmap = (delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)GraphicsDevice.Slot(
            value: Upload,
            index: 9);

        GraphicsDevice.CheckHostResult(
            resultCode: map(
                Upload,
                0,
                &noRead,
                &mapped),
            operation: "R53 versioned upload map");

        var written = default(HostRange);

        try
        {
            if (mapped == null)
            {
                throw new InvalidOperationException(message: "R53 versioned upload mapping is null.");
            }

            snapshot.Bytes.CopyTo(
                destination: new Span<byte>(
                    pointer: (byte*)mapped + snapshot.Offset,
                    length: snapshot.Bytes.Length));

            written.Begin = (nuint)snapshot.Offset;
            written.End = (nuint)(snapshot.Offset + snapshot.Bytes.Length);

            LastUploadBytes = snapshot.Bytes.Length;

            Interlocked.Add(
                location1: ref GraphicsDevice.UtilityUploadBytes,
                value: snapshot.Bytes.Length);
        }
        finally
        {
            unmap(
                Upload,
                0,
                &written);
        }
    }

    internal void SubmitAndWait(
        nint queue)
    {
        using var timing = GraphicsDevice.BeginTiming(stage: GraphicsStage.UtilitySubmit);
        using var completion = new HostCompletionFence();

        try
        {
            SubmitOrdered(queue: queue);
            completion.Wait(queue: queue);
            CompleteOrdered();
        }
        catch (Exception exception)
        {
            if (_submitted && !_completed)
            {
                Environment.FailFast(
                    message: "R53 utility GPU completion is unproven.",
                    exception: exception);
            }

            throw;
        }
    }

    // Caller retains this context until a later fence on the same queue completes.
    internal void SubmitOrdered(
        nint queue)
    {
        CloseForSubmission(queue: queue);
        var list = List;
        _submitted = true;

        ExecuteLists(
            queue: queue,
            lists: new ReadOnlySpan<nint>(
                pointer: &list,
                length: 1));
    }

    internal static void SubmitIndependentUploads(
        nint queue,
        ReadOnlySpan<UtilityContext> contexts)
    {
        if (contexts.Length is 0 or > OrderedTextureUploads.MaximumPending)
        {
            throw new ArgumentOutOfRangeException(paramName: nameof(contexts));
        }

        Span<nint> lists = stackalloc nint[contexts.Length];

        for (var index = 0; index < contexts.Length; index++)
        {
            var context = contexts[index: index];
            context.CloseForSubmission(queue: queue);
            lists[index: index] = context.List;
        }

        foreach (var context in contexts)
        {
            context._submitted = true;
        }

        ExecuteLists(
            queue: queue,
            lists: lists);
    }

    private void CloseForSubmission(
        nint queue)
    {
        if (_returned || _submitted || (Versioned && !_prepared) || queue == 0)
        {
            throw new InvalidOperationException(message: "R53 invalid utility submission.");
        }

        GraphicsDevice.CheckHostResult(
            resultCode: ((ID3D12GraphicsCommandList*)List)->Close(),
            operation: "R53 utility close");

        if (_snapshot is { } snapshot)
        {
            _versions!.MarkSubmitted(snapshot: snapshot);
        }
    }

    private static void ExecuteLists(
        nint queue,
        ReadOnlySpan<nint> lists)
    {
        fixed (nint* list = lists)
        {
            ((delegate* unmanaged[Stdcall]<nint, uint, nint*, void>)GraphicsDevice.Slot(
                value: queue,
                index: 10))(
                queue,
                (uint)lists.Length,
                list);
        }
    }

    internal void CompleteOrdered()
    {
        if (!_submitted || _completed)
        {
            throw new InvalidOperationException(message: "Utility completion without outstanding submission.");
        }

        _completed = true;

        if (_snapshot is { } done)
        {
            _versions!.CompleteAfterFenceWait(snapshot: done);
            _snapshot = null;
        }
    }

    internal void Destroy()
    {
        GraphicsDevice.ReleaseHostObject(value: List);
        GraphicsDevice.ReleaseHostObject(value: Allocator);
        GraphicsDevice.ReleaseHostObject(value: Heap);
        GraphicsDevice.ReleaseHostObject(value: Upload);

        List = 0;
        Allocator = 0;
        Heap = 0;
        Upload = 0;
    }
}
