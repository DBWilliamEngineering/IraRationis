// SPDX-License-Identifier: GPL-3.0-or-later
// ABI and comparison conventions adapted from DexNom/VIctory victory-gpu/src/list.rs.

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Device.Models;
using IraRationis.Graphics.Diagnostics.Models;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Synchronization;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    internal const int MemoryWaitTimeoutMilliseconds = 30000;
    private const int MaximumMemoryOperations = 65536;
    // Guest command-memory comparison selectors (unsigned operands).
    private const uint MemoryComparisonNever = 1;
    private const uint MemoryComparisonLess = 2;
    private const uint MemoryComparisonEqual = 3;
    private const uint MemoryComparisonLessOrEqual = 4;
    private const uint MemoryComparisonGreater = 5;
    private const uint MemoryComparisonNotEqual = 6;
    private const uint MemoryComparisonGreaterOrEqual = 7;
    private const uint MemoryComparisonAlways = 8;
    private const int MemoryScalar32Bytes = sizeof(uint);
    private const int MemoryScalar64Bytes = sizeof(ulong);
    private const uint MemoryWriteGpuTimestampFlag = 1;
    private const uint MemoryWriteCpuTimestampFlag = 2;
    private const int QueueClockCalibrationSlot = 17;
    private const string GuardedPublicationVariable = "IRX_GUARDED_MEMORY_PUBLICATION";
    private const string SkipEmptyDrawSegmentsVariable = "IRX_SKIP_EMPTY_DRAW_SEGMENTS";
    private const string FullDependencyStallTraceVariable = "IRX_TRACE_FULL_DEPENDENCY_STALLS";
    private const string ManagedPublicationVariable = "IRX_MANAGED_PUBLICATION";
    private const string ReuseStateOnlyMemorySegmentsVariable = "IRX_REUSE_STATE_ONLY_MEMORY_SEGMENTS";
    private static readonly bool EnableGuardedPublication =
        Environment.GetEnvironmentVariable(GuardedPublicationVariable) == "1";
    private static readonly bool SkipEmptyDrawSegments =
        Environment.GetEnvironmentVariable(SkipEmptyDrawSegmentsVariable) == "1";
    private static readonly bool ReuseStateOnlyMemorySegments =
        Environment.GetEnvironmentVariable(ReuseStateOnlyMemorySegmentsVariable) == "1";
    private static int _guardedPublicationUnavailable;
    private static long _guardedPublicationHits;
    private static long _guardedPublicationMisses;
    private static long _skippedEmptyDrawSegments;
    private static long _reusedStateOnlyMemorySegments;
    private static readonly bool FullDependencyStallTrace =
        Environment.GetEnvironmentVariable(FullDependencyStallTraceVariable) == "1";
    private static long _slowDependencyWaits;

    private static readonly bool ManagedPublicationEnabled =
        Environment.GetEnvironmentVariable(ManagedPublicationVariable) == "1";

    [DllImport("irx-native", EntryPoint = "IrxTryPublishResidentScalar", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory)]
    private static extern int TryPublishResidentScalar(nuint address, ulong value, uint bytes);

    private static bool TryGuardedPublication(ulong address, ulong value, int bytes)
    {
        if (!EnableGuardedPublication || Volatile.Read(ref _guardedPublicationUnavailable) != 0)
        {
            return false;
        }

        try
        {
            var accepted = ManagedPublicationEnabled
                ? ResidentPublicationPolicy.TryPublish((nuint)address, value, (uint)bytes)
                : TryPublishResidentScalar((nuint)address, value, (uint)bytes) != 0;
            var count = accepted
                ? Interlocked.Increment(ref _guardedPublicationHits)
                : Interlocked.Increment(ref _guardedPublicationMisses);

            if (count <= 2 || (count & (count - 1)) == 0)
            {
                Console.Error.WriteLine(
                    $"[graphics] IRX-R75-PUBLICATION: residentHits={Interlocked.Read(ref _guardedPublicationHits)}; kernelFallbacks={Interlocked.Read(ref _guardedPublicationMisses)}.");
            }

            return accepted;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException
                                              or BadImageFormatException)
        {
            if (Interlocked.Exchange(ref _guardedPublicationUnavailable, 1) == 0)
            {
                Console.Error.WriteLine(
                    "[graphics] IRX-R75-PUBLICATION: native export unavailable; retaining kernel writes.");
            }

            return false;
        }
    }

    // Use kernel-checked access rather than dereferencing arbitrary guest addresses.
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int ReadProcessMemory(nint process, void* address, void* buffer, nuint size,
        nuint* transferred);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int WriteProcessMemory(nint process, void* address, void* buffer, nuint size,
        nuint* transferred);

    private static bool TryReadMemory(ulong address, int bytes, out ulong value)
    {
        if (TryReadFenceAddress(address, bytes, out value))
        {
            return true;
        }

        ulong raw = 0;

        nuint transferred = 0;

        var readSucceeded = ReadProcessMemory(-1, (void*)(nuint)address, &raw, (nuint)bytes, &transferred);

        value = raw;

        return readSucceeded != 0 && transferred == (nuint)bytes;
    }

    private static void PublishMemory(ulong address, ulong value, int bytes)
    {
        PublishMemoryCore(address, value, bytes);
        WakeCommandMemoryWaiters(address);
    }

    private static void PublishMemoryCore(ulong address, ulong value, int bytes)
    {
        using (BeginTiming(GraphicsStage.FencePublication))
        {
            if (TryPublishFenceAddress(address, value, bytes))
            {
                return;
            }
        }

        using (BeginTiming(GraphicsStage.GuardedPublication))
        {
            if (TryGuardedPublication(address, value, bytes))
            {
                return;
            }
        }

        using var kernelTiming = BeginTiming(GraphicsStage.KernelPublication);
        nuint transferred = 0;

        if (WriteProcessMemory(-1, (void*)(nuint)address, &value, (nuint)bytes, &transferred) == 0 ||
            transferred != (nuint)bytes)
        {
            Environment.FailFast($"[graphics] Deferred memory write failed: address=0x{address:X}, bytes={bytes}.");
        }
    }

    private static void RecordMemoryWrite(nint self, ulong address, ulong value, int bytes, uint flags)
    {
        var state = StateFor(self);

        if (address == 0 || address % (ulong)bytes != 0 || state.MemoryBoundaries.Count >= MaximumMemoryOperations)
        {
            Environment.FailFast("[graphics] Invalid command memory write address or count.");
        }

        SealMemoryBoundary(self, state, new MemoryWrite(address, value, bytes, flags), null);
        TraceCommandDependency(CommandDependencyEvent.WriteRecorded, 0, self, state.MemoryBoundaries.Count - 1,
            address, value, bytes, flags);
    }

    private static void RecordMemoryWait(nint self, ulong address, uint comparison, ulong reference, int bytes)
    {
        var state = StateFor(self);

        if (address == 0 || address % (ulong)bytes != 0 || comparison is < 1 or > 8 ||
            state.MemoryBoundaries.Count >= MaximumMemoryOperations)
        {
            Environment.FailFast("[graphics] Invalid command memory wait address, comparison or count.");
        }

        SealMemoryBoundary(self, state, null, new MemoryWait(address, comparison, reference, bytes));
        TraceCommandDependency(CommandDependencyEvent.WaitRecorded, 0, self, state.MemoryBoundaries.Count - 1,
            address, reference, bytes, comparison);
    }

    // Close the preceding packet range before opening the next. The guest list remains open.
    // The guest allocator owns all host command memory until its normal fence/reset lifecycle.
    private static void SealMemoryBoundary(nint self, RecordedCommandState state, MemoryWrite? write, MemoryWait? wait,
        DeferredCopy? copy = null, VertexFetchDrawBoundary? draw = null, RectangleDrawBoundary? rectangle = null,
        TexturedDrawBoundary? textured = null, ColorLutComputeBoundary? compute = null,
        PlanarColorDrawBoundary? planarColor = null, IndexedUiBoundary? indexedUi = null,
        PlanarColorTextureBinding? entityMaskInput = null, MeshStencilPreparation? meshPreparation = null,
        bool meshComplete = false)
    {
        using var stageTiming = BeginTiming(GraphicsStage.SealBoundary);

        var current = Host(self);
        var boundary = new MemoryBoundary(current, write, wait, copy, draw, rectangle, textured, compute, planarColor,
            indexedUi, entityMaskInput, meshPreparation, meshComplete);

        if (current == 0) // Synthetic ABI probe only.
        {
            state.MemoryBoundaries.Add(boundary);

            return;
        }

        if (!state.HasHostGpuWork && TryKeepOpenHostSegment(boundary, state))
        {
            return;
        }

        ReportR3BoundaryOnce();

        var resultCode = ((ID3D12GraphicsCommandList*)current)->Close();

        if (resultCode < 0)
        {
            var boundaryName = entityMaskInput != null ? "entity-mask" :
                indexedUi.HasValue ? "indexed-ui" :
                planarColor.HasValue ? "planar-color" :
                compute != null ? "compute" :
                textured.HasValue ? "textured-rectangle" :
                rectangle.HasValue ? "rectangle" :
                draw.HasValue ? "vertex-fetch" :
                write.HasValue ? "write" :
                wait.HasValue ? "wait" : "copy";

            ReportHostCloseFailure(self, resultCode, boundaryName);

            Environment.FailFast($"[graphics] IRX-GFX-CLOSE-R3: closing memory segment failed: 0x{resultCode:X8}.");
        }

        var device = (nint)_host;
        var allocator = Host(*(nint*)(self + ListAllocator));
        var id = HostListId;

        nint next = 0;

        resultCode = ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint, nint, Guid*, nint*, int>)Slot(device,
                HostCreateCommandListSlot))
            (device, 0, NativeExecutionKind(*(uint*)(self + 0x10)), allocator, 0, &id, &next);

        if (resultCode < 0 || next == 0)
        {
            Environment.FailFast($"[graphics] Opening memory segment failed: 0x{resultCode:X8}.");
        }

        state.MemoryBoundaries.Add(boundary);

        var enhanced = *(nint*)(self + ListEnhancedHost);

        if (enhanced != 0)
        {
            _ = HostRelease(enhanced);

            *(nint*)(self + ListEnhancedHost) = 0;
        }

        *(nint*)(self + ListHost) = next;

        state.HasHostGpuWork = false;

        state.LastHostCommand = null;

        state.HostCommandCount = 0;

        ReplayRasterState(self, state);
    }

    private static bool TryKeepOpenHostSegment(MemoryBoundary boundary, RecordedCommandState state)
    {
        if (SkipEmptyDrawSegments && boundary.IsDrawPreparation)
        {
            Interlocked.Increment(ref _skippedEmptyDrawSegments);
        }
        else if (ReuseStateOnlyMemorySegments && boundary.IsScalarMemoryBoundary)
        {
            Interlocked.Increment(ref _reusedStateOnlyMemorySegments);
        }
        else if (boundary.Copy?.BufferStore is null)
        {
            return false;
        }

        // Preserve the guest's ordered CPU action and queue fence without submitting the state-only list.
        state.MemoryBoundaries.Add(boundary with { Host = 0 });

        return true;
    }

    private static bool CompareMemory(ulong value, ulong reference, uint comparison, int bytes)
    {
        if (bytes != MemoryScalar32Bytes)
        {
            return comparison switch
            {
                MemoryComparisonNever => false,
                MemoryComparisonLess => value < reference,
                MemoryComparisonEqual => value == reference,
                MemoryComparisonLessOrEqual => value <= reference,
                MemoryComparisonGreater => value > reference,
                MemoryComparisonNotEqual => value != reference,
                MemoryComparisonGreaterOrEqual => value >= reference,
                MemoryComparisonAlways => true,
                _ => false
            };
        }

        value = (uint)value;

        reference = (uint)reference;

        return comparison switch
        {
            MemoryComparisonNever => false,
            MemoryComparisonLess => value < reference,
            MemoryComparisonEqual => value == reference,
            MemoryComparisonLessOrEqual => value <= reference,
            MemoryComparisonGreater => value > reference,
            MemoryComparisonNotEqual => value != reference,
            MemoryComparisonGreaterOrEqual => value >= reference,
            MemoryComparisonAlways => true,
            _ => false
        };
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Write32(nint self, ulong address, uint value, uint flush, uint flags)
    {
        RecordMemoryWrite(self, address, value, 4, 0);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Write64(nint self, ulong address, ulong value, uint flush, uint flags)
    {
        RecordMemoryWrite(self, address, value, 8, flags);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void WaitValue32(nint self, ulong address, uint comparison, ulong reference)
    {
        RecordMemoryWait(self, address, comparison, reference, 4);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void WaitValue64(nint self, ulong address, uint comparison, ulong reference)
    {
        RecordMemoryWait(self, address, comparison, reference, 8);
    }

    private static void RegisterCommandMemoryMethods(nint* table, bool newer)
    {
        var shift = newer ? 2 : 0;

        table[69 + shift] =
            (nint)(delegate* unmanaged[Stdcall]<nint, ulong, uint, uint, uint, void>)&Write32;

        table[70 + shift] =
            (nint)(delegate* unmanaged[Stdcall]<nint, ulong, ulong, uint, uint, void>)&Write64;

        table[71 + shift] =
            (nint)(delegate* unmanaged[Stdcall]<nint, ulong, uint, ulong, void>)&WaitValue32;

        table[72 + shift] =
            (nint)(delegate* unmanaged[Stdcall]<nint, ulong, uint, ulong, void>)&WaitValue64;

        // InitializeTables constructs both queue tables before building either list.
        RegisterPageMappingMethods(newer);
    }

    private static void ValidateCommandMemoryRegistration()
    {
        ValidatePageMappingRegistration();

        for (var slot = 69; slot <= 72; slot++)
        {
            var old = ((nint*)_listOld)[slot];

            if (old == MissingAddress(slot) || ((nint*)_listNew)[slot + 2] != old)
            {
                throw new InvalidOperationException($"Command memory ABI registration failed at slot {slot}.");
            }
        }
    }

    private static string? CommandMemoryStatus(string kind, int slot)
    {
        return (kind == "list-old" && slot is >= 69 and <= 72) ||
               (kind == "list-new" && slot is >= 71 and <= 74)
            ? "registered-segmented-sync"
            : null;
    }

    private static bool HasCommandMemory(nint list)
    {
        return CommandStates.TryGetValue(list, out var state) &&
               state.MemoryBoundaries.Count != 0;
    }

    private static void AwaitCommandMemory(MemoryWait wait, nint queue = 0, nint list = 0, int segmentIndex = -1,
        RecordedCommandState? recordingState = null)
    {
        using var stageTiming = BeginTiming(GraphicsStage.GuestWait);

        TraceCommandDependency(CommandDependencyEvent.WaitEntered, queue, list, segmentIndex,
            wait.Address, wait.Reference, wait.Bytes, wait.Comparison);

        var started = Stopwatch.GetTimestamp();
        var wake = GetCommandMemoryWakeBucket(wait.Address);

        SetAsyncQueueMemoryWait(wait.Address, list, segmentIndex, wait.Reference, wait.Comparison, wait.Bytes);

        var reportedSlow = false;

        for (;;)
        {
            var version = Volatile.Read(ref wake.Version);

            if (!TryReadMemory(wait.Address, wait.Bytes, out var value))
            {
                Environment.FailFast($"[graphics] Unmapped command memory wait: 0x{wait.Address:X}.");
            }

            if (CompareMemory(value, wait.Reference, wait.Comparison, wait.Bytes))
            {
                RecordGuestWait(Stopwatch.GetTimestamp() - started);
                TraceCommandDependency(CommandDependencyEvent.WaitSatisfied, queue, list, segmentIndex,
                    wait.Address, value, wait.Bytes, wait.Comparison);

                SetAsyncQueueMemoryWait(0, 0, -1, 0, 0, 0);

                return;
            }

            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

            if (!reportedSlow && elapsed >= 1000)
            {
                reportedSlow = true;

                var count = Interlocked.Increment(ref _slowDependencyWaits);

                if (FullDependencyStallTrace || count <= 4 || (count & (count - 1)) == 0)
                {
                    Console.Error.WriteLine($"[graphics] IRX-DEPENDENCY-STALL elapsedMs={elapsed:F0}; " +
                        $"count={count}; queue=0x{queue:X}; address=0x{wait.Address:X}; " +
                        $"reference=0x{wait.Reference:X}; current=0x{value:X}.");
                }

                if (FullDependencyStallTrace && CommandDependencyHistory != null)
                {
                    ReportCommandDependencyFailure(wait, queue, list, segmentIndex, value, recordingState);
                }
            }

            if (elapsed >= MemoryWaitTimeoutMilliseconds)
            {
                ReportCommandDependencyFailure(wait, queue, list, segmentIndex, value, recordingState);

                // The diagnostic scan and console I/O can take time. A real producer may
                // publish while the snapshot is being written. Recheck actual memory.
                if (!TryReadMemory(wait.Address, wait.Bytes, out var finalValue))
                {
                    Environment.FailFast($"[graphics] Unmapped command memory wait: 0x{wait.Address:X}.");
                }

                if (CompareMemory(finalValue, wait.Reference, wait.Comparison, wait.Bytes))
                {
                    RecordGuestWait(Stopwatch.GetTimestamp() - started);

                    TraceCommandDependency(
                        CommandDependencyEvent.WaitSatisfied,
                        queue,
                        list,
                        segmentIndex,
                        wait.Address,
                        finalValue,
                        wait.Bytes,
                        wait.Comparison);

                    SetAsyncQueueMemoryWait(
                        0,
                        0,
                        -1,
                        0,
                        0,
                        0);

                    return;
                }

                Environment.FailFast(
                    $"[graphics] Command memory wait timed out: address=0x{wait.Address:X}, comparison={wait.Comparison}, reference=0x{wait.Reference:X}, current=0x{finalValue:X}. Producer dependency unresolved.");
            }

            WaitForCommandMemoryPublication(wake, version);
        }
    }

    private static void WaitForHostCompletion(nint queue)
    {
        using var completion = new HostCompletionFence();

        completion.Wait(queue);
    }

    private static bool SubmitWithCommandMemory(nint queue, nint list, nint hostList)
    {
        _ = CommandStates.TryGetValue(list, out var state);

        return SubmitCapturedCommandMemory(queue, list, hostList, state);
    }

    private static bool SubmitCapturedCommandMemory(nint queue, nint list, nint hostList, RecordedCommandState? state)
    {
        using var stageTiming = BeginTiming(GraphicsStage.SegmentedSubmit);

        var attachmentWrites = state?.AttachmentWrites;
        var nextAttachmentWrite = 0;
        var segmentIndex = 0;

        if (state is not null && state.MemoryBoundaries.Count != 0)
        {
            using var completion = new HostCompletionFence();
            using var ordered = EnableOrderedTextureUploads && !EnableColorFlow && !EnableInputColorTrace &&
                                !EnableTextureIntermediatePreview && !EnableGuestPreviewWindow
                ? new OrderedTextureUploads(queue, EnableBatchedTextureUploads)
                : null;

            MeshStencilPreparation? pendingDiagnosticMesh = null;

            var omitPendingMesh = false;

            foreach (var boundary in state.MemoryBoundaries)
            {
                ordered?.SubmitBeforeConsumer();

                var segment = boundary.Host;

                if (omitPendingMesh)
                {
                    if (!boundary.MeshComplete || segment == 0 || segmentIndex == 0 ||
                        state.MemoryBoundaries[segmentIndex - 1].MeshPreparation is null ||
                        boundary.MeshPreparation != null || HasDeferredDraw(boundary) ||
                        boundary.Write.HasValue || boundary.Wait.HasValue || boundary.Copy.HasValue ||
                        boundary.Compute != null || boundary.EntityMaskInput != null ||
                        (attachmentWrites != null && nextAttachmentWrite < attachmentWrites.Count &&
                         attachmentWrites[nextAttachmentWrite].SegmentIndex <= segmentIndex))
                    {
                        Environment.FailFast("[graphics] Cannot omit a non-isolated mesh segment.");
                    }

                    segment = 0;
                }

                if (IsSkippedDeferredDrawCompletion(boundary))
                {
                    // The preparation/completion pair owns only its isolated native draw.
                    // Reject malformed or mixed boundaries rather than losing unrelated work.
                    if (segment == 0 || segmentIndex == 0 ||
                        !IsMatchingDeferredDrawPair(state.MemoryBoundaries[segmentIndex - 1], boundary) ||
                        (attachmentWrites != null && nextAttachmentWrite < attachmentWrites.Count &&
                         attachmentWrites[nextAttachmentWrite].SegmentIndex <= segmentIndex))
                    {
                        Environment.FailFast("[graphics] Cannot skip a non-isolated deferred draw segment.");
                    }

                    segment = 0;
                }

                if (segment != 0)
                {
                    ((delegate* unmanaged[Stdcall]<nint, uint, nint*, void>)Slot(queue, HostExecuteCommandListsSlot))
                        (queue, 1, &segment);
                }

                var fenceStage = (segment != 0, ordered?.HasPendingUploads == true,
                        ordered?.HasPendingLutDispatch == true, boundary.IsScalarMemoryBoundary)
                    switch
                    {
                        (true, _, _, _) => GraphicsStage.SegmentFenceWait,
                        (_, true, _, _) => GraphicsStage.UploadFenceWait,
                        (_, _, true, _) => GraphicsStage.LutDispatchFenceWait,
                        (_, _, _, true) => GraphicsStage.StateOnlyMemoryFenceWait,
                        _ => GraphicsStage.EmptyPreparationFenceWait
                    };

                // Every preceding scalar-only boundary has completed its native
                // work, then performs only CPU memory publication/comparison. On
                // the async FIFO lane, a consecutive empty scalar/preparation
                // segment without ordered uploads has no new GPU work to fence.
                var reuseCompletedFence = AsyncQueueSchedulingEnabled && segmentIndex > 0 && segment == 0 &&
                    ordered?.HasPendingUploads != true && ordered?.HasPendingLutDispatch != true &&
                    IsIsolatedScalarBoundary(state.MemoryBoundaries[segmentIndex - 1]) &&
                    (attachmentWrites == null || nextAttachmentWrite >= attachmentWrites.Count ||
                     attachmentWrites[nextAttachmentWrite].SegmentIndex > segmentIndex);

                if (!reuseCompletedFence)
                {
                    using (BeginTiming(fenceStage))
                    {
                        completion.Wait(queue);
                    }
                }

                MarkSubmittedAttachmentWrites(queue, attachmentWrites, segmentIndex++, ref nextAttachmentWrite);
                ordered?.CompleteAfterFence();

                if (boundary.Write is { } write)
                {
                    PublishCommandWrite(queue, write, list, segmentIndex - 1);
                }

                if (boundary.Copy is { } copy)
                {
                    ExecuteDeferredCopy(copy, queue);
                }

                if (boundary.Wait is { } wait)
                {
                    AwaitCommandMemory(wait, queue, list, segmentIndex - 1, state);
                }

                if (HasDeferredDraw(boundary))
                {
                    ExecuteRecoverableDrawBoundary(queue, boundary, ordered);
                }

                if (boundary.Compute is { } compute)
                {
                    try
                    {
                        ExecuteColorLutCompute(queue, compute, EnableOrderedLutDispatch ? ordered : null);
                    }
                    catch (Exception exception)
                    {
                        Environment.FailFast($"[graphics] R17 compute submission failed: {exception.Message}",
                            exception);
                    }
                }

                // All isolated deferred draw preparation/completion is handled by the shared router.

                if (boundary.EntityMaskInput is { } entityMaskInput)
                {
                    PrepareEntityMaskInput(queue, entityMaskInput, ordered);
                }

                if (boundary.MeshPreparation is { } meshPreparation)
                {
                    try
                    {
                        PrepareMeshStencil(queue, meshPreparation);
                        pendingDiagnosticMesh = meshPreparation;
                    }
                    catch (MeshInputUnavailable unavailable)
                    {
                        if (!TryOmitUnavailableProducer("MeshStencilPreparation", unavailable.Message))
                        {
                            Environment.FailFast($"[graphics] Mesh stencil preparation failed: {unavailable.Message}", unavailable);
                        }

                        pendingDiagnosticMesh = null;
                        omitPendingMesh = true;
                    }
                    catch (Exception exception)
                    {
                        Environment.FailFast($"[graphics] Mesh stencil preparation failed: {exception.Message}",
                            exception);
                    }
                }

                if (boundary.MeshComplete)
                {
                    if (omitPendingMesh)
                    {
                        omitPendingMesh = false;

                        continue;
                    }

                    if (pendingDiagnosticMesh is { } mesh)
                    {
                        MarkCompletedDiagnosticMesh(queue, mesh);
                        pendingDiagnosticMesh = null;
                    }

                    Console.Error.WriteLine("[graphics] Mesh stencil GPU fence completed (diagnostic dispatch).");
                }

                // No deferred draw is submitted outside the shared isolated-draw router.
            }

            if (omitPendingMesh)
            {
                Environment.FailFast("[graphics] Omitted mesh preparation has no completion boundary.");
            }
        }

        ((delegate* unmanaged[Stdcall]<nint, uint, nint*, void>)Slot(queue, HostExecuteCommandListsSlot))
            (queue, 1, &hostList);
        // Publication is used as completed texture authority, not merely as
        // submission provenance. In particular, another async lane may inspect it.
        if (attachmentWrites != null && nextAttachmentWrite < attachmentWrites.Count)
        {
            WaitForHostCompletion(queue);
            MarkSubmittedAttachmentWrites(queue, attachmentWrites, segmentIndex, ref nextAttachmentWrite);

            return true;
        }

        return false;
    }

    private static bool IsIsolatedScalarBoundary(in MemoryBoundary boundary)
    {
        return boundary.IsScalarMemoryBoundary && !boundary.Copy.HasValue && !HasDeferredDraw(boundary) &&
               boundary.Compute is null && boundary.EntityMaskInput is null && boundary.MeshPreparation is null &&
               !boundary.MeshComplete;
    }

    private static void MarkSubmittedAttachmentWrites(nint queue, List<AttachmentWrite>? attachmentWrites,
        int segmentIndex, ref int nextAttachmentWrite)
    {
        while (attachmentWrites != null && nextAttachmentWrite < attachmentWrites.Count &&
               attachmentWrites[nextAttachmentWrite].SegmentIndex == segmentIndex)
        {
            var write = attachmentWrites[nextAttachmentWrite];

            if (write.DepthStencilPlanes != 0)
            {
                PublishDepthStencilPlanes(write.Resource, queue, write.DepthStencilPlanes, write.CompleteCoverage);
            }
            else if (write.SubresourceCount == 0)
            {
                MarkGpuWrite(write.Resource, queue);
            }
            else
            {
                MarkSubmittedColorSubresources(queue, write);
            }

            nextAttachmentWrite++;
        }
    }

    private static void PublishCommandWrite(nint queue, MemoryWrite write, nint list = 0, int segmentIndex = -1)
    {
        using var stageTiming = BeginTiming(GraphicsStage.PublishWrite);

        TraceCommandDependency(CommandDependencyEvent.WriteEntered, queue, list, segmentIndex,
            write.Address, write.Value, write.Bytes, write.Flags);

        var value = write.Value;

        switch (write.Bytes)
        {
            case MemoryScalar64Bytes when write.Flags == MemoryWriteGpuTimestampFlag:
            {
                using var calibrationTiming = BeginTiming(GraphicsStage.ClockCalibration);

                ulong gpu = 0, cpu = 0;
                // ID3D12CommandQueue::GetClockCalibration is slot 17.
                var resultCode =
                    ((delegate* unmanaged[Stdcall]<nint, ulong*, ulong*, int>)Slot(queue, QueueClockCalibrationSlot))(queue, &gpu, &cpu);

                if (resultCode < 0)
                {
                    Environment.FailFast($"[graphics] GPU clock calibration failed: 0x{resultCode:X8}.");
                }

                value = gpu;

                break;
            }

            case MemoryScalar64Bytes when write.Flags == MemoryWriteCpuTimestampFlag:
                value = (ulong)Stopwatch.GetTimestamp();

                break;
        }

        using (BeginTiming(GraphicsStage.MemoryPublication))
        {
            PublishMemory(write.Address, value, write.Bytes);
        }

        TraceCommandDependency(CommandDependencyEvent.WritePublished, queue, list, segmentIndex,
            write.Address, value, write.Bytes, write.Flags);
    }

    private static void VerifyCommandMemoryComparisonContracts()
    {
        if (CompareMemory(0, 0xD3C, 7, 8) || !CompareMemory(0xD3C, 0xD3C, 7, 8) ||
            !CompareMemory(ulong.MaxValue, 0xD3C, 7, 8) ||
            CompareMemory(0x100000000, 1, 7, 4) || !CompareMemory(0x100000001, 1, 7, 4) ||
            !CompareMemory(0x80000000, 0x7FFFFFFF, 7, 4))
        {
            throw new InvalidOperationException("Command memory unsigned comparison contract failed.");
        }
    }

    private static void VerifyCommandMemoryAbi()
    {
        VerifyCommandMemoryWakeContracts();
        VerifyCommandMemoryComparisonContracts();
        ValidateCommandMemoryRegistration();

        VerifyPageMappingPlan();

        VerifyTextureTexturePlan();

        var list = (nint)NativeMemory.AllocZeroed(0x980);

        try
        {
            ((GraphicsObjectHeader*)list)->Table = _listNew;

            LiveObjects[list] = _listNew;

            var table = (nint*)_listNew;
            var target = 0xAABBCCDDEEFF0011;
            var address = (ulong)&target;
            var wait = (delegate* unmanaged[Stdcall]<nint, ulong, uint, ulong, void>)table[73];

            wait(list, address, 3, 0xEEFF0011);

            var write = (delegate* unmanaged[Stdcall]<nint, ulong, uint, uint, uint, void>)table[71];

            write(list, address, 0x12345678, 0, 0);

            var wide = (delegate* unmanaged[Stdcall]<nint, ulong, ulong, uint, uint, void>)table[72];

            wide(list, address, 42, 0, 0);

            wait(list, address, 3, 42);

            var state = StateFor(list);

            if (target != 0xAABBCCDDEEFF0011 || state.MemoryBoundaries.Count != 4
                                             || state.MemoryBoundaries[0].Wait == null
                                             || state.MemoryBoundaries[1].Write?.Bytes != 4
                                             || state.MemoryBoundaries[2].Write?.Value != 42
                                             || state.MemoryBoundaries[3].Wait?.Reference != 42
                                             || state.MemoryBoundaries[3].IsDrawPreparation
                                             || !CompareMemory(target, 0xEEFF0011, 3, 4)
                                             || CompareMemory(target, 0xEEFF0011, 3, 8)
                                             || !TryReadMemory(address, 8, out var read) || read != target)
            {
                throw new InvalidOperationException("Command memory recording ABI failed.");
            }

            PublishMemory(address, 0x12345678, 4);

            if (target != 0xAABBCCDD12345678)
            {
                throw new InvalidOperationException("Command memory write width failed.");
            }

            VerifyVertexFetchBoundaryRecording(list, state);

            ReleaseCommandState(list);

            if (HasCommandMemory(list))
            {
                throw new InvalidOperationException("Command memory reset cleanup failed.");
            }
        }
        finally
        {
            ReleaseCommandState(list);

            _ = LiveObjects.TryRemove(list, out _);

            NativeMemory.Free((void*)list);
        }

        Console.WriteLine("[graphics-probe] Command memory write/wait ABI passed (CPU synthetic checks only).");
    }
}
