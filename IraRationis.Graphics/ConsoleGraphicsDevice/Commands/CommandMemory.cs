// /*
//  * @file CommandMemory.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Commands\CommandMemory.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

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
        Environment.GetEnvironmentVariable(variable: GuardedPublicationVariable) == "1";
    private static readonly bool SkipEmptyDrawSegments =
        Environment.GetEnvironmentVariable(variable: SkipEmptyDrawSegmentsVariable) == "1";
    private static readonly bool ReuseStateOnlyMemorySegments =
        Environment.GetEnvironmentVariable(variable: ReuseStateOnlyMemorySegmentsVariable) == "1";

    private static int _guardedPublicationUnavailable;

    private static long _guardedPublicationHits;

    private static long _guardedPublicationMisses;

    private static long _skippedEmptyDrawSegments;

    private static long _reusedStateOnlyMemorySegments;

    private static readonly bool FullDependencyStallTrace =
        Environment.GetEnvironmentVariable(variable: FullDependencyStallTraceVariable) == "1";

    private static long _slowDependencyWaits;

    private static readonly bool ManagedPublicationEnabled =
        Environment.GetEnvironmentVariable(variable: ManagedPublicationVariable) == "1";

    [DllImport(
         dllName: "irx-native",
         EntryPoint = "IrxTryPublishResidentScalar",
         ExactSpelling = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.ApplicationDirectory)]
    private static extern int TryPublishResidentScalar(
        nuint address,
        ulong value,
        uint bytes);

    private static bool TryGuardedPublication(
        ulong address,
        ulong value,
        int bytes)
    {
        if (!EnableGuardedPublication || Volatile.Read(location: ref _guardedPublicationUnavailable) != 0)
        {
            return false;
        }

        try
        {
            var accepted = ManagedPublicationEnabled
                ? ResidentPublicationPolicy.TryPublish(
                    address: (nuint)address,
                    value: value,
                    bytes: (uint)bytes)
                : TryPublishResidentScalar(
                    address: (nuint)address,
                    value: value,
                    bytes: (uint)bytes)
                != 0;

            var count = accepted
                ? Interlocked.Increment(location: ref _guardedPublicationHits)
                : Interlocked.Increment(location: ref _guardedPublicationMisses);

            if (count <= 2 || (count & (count - 1)) == 0)
            {
                Console.Error.WriteLine(
                    value:
                    $"[graphics] IRX-R75-PUBLICATION: residentHits={Interlocked.Read(location: ref _guardedPublicationHits)}; kernelFallbacks={Interlocked.Read(location: ref _guardedPublicationMisses)}.");
            }

            return accepted;
        }
        catch (Exception exception) when (exception is DllNotFoundException
                                              or EntryPointNotFoundException
                                              or BadImageFormatException)
        {
            if (Interlocked.Exchange(
                    location1: ref _guardedPublicationUnavailable,
                    value: 1)
                == 0)
            {
                Console.Error.WriteLine(
                    value: "[graphics] IRX-R75-PUBLICATION: native export unavailable; retaining kernel writes.");
            }

            return false;
        }
    }

    // Use kernel-checked access rather than dereferencing arbitrary guest addresses.
    [DllImport(
        dllName: "kernel32.dll",
        ExactSpelling = true)]
    private static extern int ReadProcessMemory(
        nint process,
        void* address,
        void* buffer,
        nuint size,
        nuint* transferred);

    [DllImport(
        dllName: "kernel32.dll",
        ExactSpelling = true)]
    private static extern int WriteProcessMemory(
        nint process,
        void* address,
        void* buffer,
        nuint size,
        nuint* transferred);

    private static bool TryReadMemory(
        ulong address,
        int bytes,
        out ulong value)
    {
        if (TryReadFenceAddress(
                address: address,
                bytes: bytes,
                value: out value))
        {
            return true;
        }

        ulong raw = 0;

        nuint transferred = 0;

        var readSucceeded = ReadProcessMemory(
            process: -1,
            address: (void*)(nuint)address,
            buffer: &raw,
            size: (nuint)bytes,
            transferred: &transferred);

        value = raw;

        return readSucceeded != 0 && transferred == (nuint)bytes;
    }

    private static void PublishMemory(
        ulong address,
        ulong value,
        int bytes)
    {
        PublishMemoryCore(
            address: address,
            value: value,
            bytes: bytes);

        WakeCommandMemoryWaiters(address: address);
    }

    private static void PublishMemoryCore(
        ulong address,
        ulong value,
        int bytes)
    {
        using (BeginTiming(stage: GraphicsStage.FencePublication))
        {
            if (TryPublishFenceAddress(
                    address: address,
                    value: value,
                    bytes: bytes))
            {
                return;
            }
        }

        using (BeginTiming(stage: GraphicsStage.GuardedPublication))
        {
            if (TryGuardedPublication(
                    address: address,
                    value: value,
                    bytes: bytes))
            {
                return;
            }
        }

        using var kernelTiming = BeginTiming(stage: GraphicsStage.KernelPublication);
        nuint transferred = 0;

        if (WriteProcessMemory(
                process: -1,
                address: (void*)(nuint)address,
                buffer: &value,
                size: (nuint)bytes,
                transferred: &transferred)
            == 0
            || transferred != (nuint)bytes)
        {
            Environment.FailFast(
                message: $"[graphics] Deferred memory write failed: address=0x{address:X}, bytes={bytes}.");
        }
    }

    private static void RecordMemoryWrite(
        nint self,
        ulong address,
        ulong value,
        int bytes,
        uint flags)
    {
        var state = StateFor(self: self);

        if (address == 0 || address % (ulong)bytes != 0 || state.MemoryBoundaries.Count >= MaximumMemoryOperations)
        {
            Environment.FailFast(message: "[graphics] Invalid command memory write address or count.");
        }

        SealMemoryBoundary(
            self: self,
            state: state,
            write: new MemoryWrite(
                Address: address,
                Value: value,
                Bytes: bytes,
                Flags: flags),
            wait: null);

        TraceCommandDependency(
            kind: CommandDependencyEvent.WriteRecorded,
            queue: 0,
            list: self,
            segment: state.MemoryBoundaries.Count - 1,
            address: address,
            value: value,
            bytes: bytes,
            flags: flags);
    }

    private static void RecordMemoryWait(
        nint self,
        ulong address,
        uint comparison,
        ulong reference,
        int bytes)
    {
        var state = StateFor(self: self);

        if (address == 0
            || address % (ulong)bytes != 0
            || comparison is < 1 or > 8
            || state.MemoryBoundaries.Count >= MaximumMemoryOperations)
        {
            Environment.FailFast(message: "[graphics] Invalid command memory wait address, comparison or count.");
        }

        SealMemoryBoundary(
            self: self,
            state: state,
            write: null,
            wait: new MemoryWait(
                Address: address,
                Comparison: comparison,
                Reference: reference,
                Bytes: bytes));

        TraceCommandDependency(
            kind: CommandDependencyEvent.WaitRecorded,
            queue: 0,
            list: self,
            segment: state.MemoryBoundaries.Count - 1,
            address: address,
            value: reference,
            bytes: bytes,
            flags: comparison);
    }

    // Close the preceding packet range before opening the next. The guest list remains open.
    // The guest allocator owns all host command memory until its normal fence/reset lifecycle.
    private static void SealMemoryBoundary(
        nint self,
        RecordedCommandState state,
        MemoryWrite? write,
        MemoryWait? wait,
        DeferredCopy? copy = null,
        VertexFetchDrawBoundary? draw = null,
        RectangleDrawBoundary? rectangle = null,
        TexturedDrawBoundary? textured = null,
        ColorLutComputeBoundary? compute = null,
        PlanarColorDrawBoundary? planarColor = null,
        IndexedUiBoundary? indexedUi = null,
        PlanarColorTextureBinding? entityMaskInput = null,
        MeshStencilPreparation? meshPreparation = null,
        bool meshComplete = false)
    {
        using var stageTiming = BeginTiming(stage: GraphicsStage.SealBoundary);

        // Native occlusion queries must begin and end in the same host list.
        // A segment split would invalidate the result; never silently close it.
        if (state.OpenNativeQueries != 0)
        {
            Environment.FailFast(message: "[graphics] Cannot split a host command list with an open native query.");
        }

        var current = Host(value: self);

        var boundary = new MemoryBoundary(
            Host: current,
            Write: write,
            Wait: wait,
            Copy: copy,
            Draw: draw,
            Rectangle: rectangle,
            Textured: textured,
            Compute: compute,
            PlanarColor: planarColor,
            IndexedUi: indexedUi,
            EntityMaskInput: entityMaskInput,
            MeshPreparation: meshPreparation,
            MeshComplete: meshComplete);

        if (current == 0) // Synthetic ABI probe only.
        {
            state.MemoryBoundaries.Add(item: boundary);

            return;
        }

        if (!state.HasHostGpuWork
            && TryKeepOpenHostSegment(
                boundary: boundary,
                state: state))
        {
            return;
        }

        ReportR3BoundaryOnce();

        var resultCode = ((ID3D12GraphicsCommandList*)current)->Close();

        if (resultCode < 0)
        {
            var boundaryName = entityMaskInput != null
                ? "entity-mask"
                : indexedUi.HasValue
                    ? "indexed-ui"
                    : planarColor.HasValue
                        ? "planar-color"
                        : compute != null
                            ? "compute"
                            : textured.HasValue
                                ? "textured-rectangle"
                                : rectangle.HasValue
                                    ? "rectangle"
                                    : draw.HasValue
                                        ? "vertex-fetch"
                                        : write.HasValue
                                            ? "write"
                                            : wait.HasValue
                                                ? "wait"
                                                : "copy";

            ReportHostCloseFailure(
                self: self,
                resultCode: resultCode,
                boundary: boundaryName);

            Environment.FailFast(
                message: $"[graphics] IRX-GFX-CLOSE-R3: closing memory segment failed: 0x{resultCode:X8}.");
        }

        var device = (nint)_host;
        var allocator = Host(value: *(nint*)(self + ListAllocator));
        var id = HostListId;

        nint next = 0;

        resultCode = ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint, nint, Guid*, nint*, int>)Slot(
            value: device,
            index: HostCreateCommandListSlot))(
            device,
            0,
            NativeExecutionKind(guestKind: *(uint*)(self + 0x10)),
            allocator,
            0,
            &id,
            &next);

        if (resultCode < 0 || next == 0)
        {
            Environment.FailFast(message: $"[graphics] Opening memory segment failed: 0x{resultCode:X8}.");
        }

        state.MemoryBoundaries.Add(item: boundary);

        var enhanced = *(nint*)(self + ListEnhancedHost);

        if (enhanced != 0)
        {
            _ = HostRelease(value: enhanced);

            *(nint*)(self + ListEnhancedHost) = 0;
        }

        *(nint*)(self + ListHost) = next;

        state.HasHostGpuWork = false;

        state.LastHostCommand = null;

        state.HostCommandCount = 0;

        ReplayRasterState(
            self: self,
            state: state);
    }

    private static bool TryKeepOpenHostSegment(
        MemoryBoundary boundary,
        RecordedCommandState state)
    {
        if (SkipEmptyDrawSegments && boundary.IsDrawPreparation)
        {
            Interlocked.Increment(location: ref _skippedEmptyDrawSegments);
        }
        else if (ReuseStateOnlyMemorySegments && boundary.IsScalarMemoryBoundary)
        {
            Interlocked.Increment(location: ref _reusedStateOnlyMemorySegments);
        }
        else if (boundary.Copy?.BufferStore is null)
        {
            return false;
        }

        // Preserve the guest's ordered CPU action and queue fence without submitting the state-only list.
        state.MemoryBoundaries.Add(item: boundary with { Host = 0 });

        return true;
    }

    private static bool CompareMemory(
        ulong value,
        ulong reference,
        uint comparison,
        int bytes)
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
                var _ => false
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
            var _ => false
        };
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Write32(
        nint self,
        ulong address,
        uint value,
        uint flush,
        uint flags)
    {
        RecordMemoryWrite(
            self: self,
            address: address,
            value: value,
            bytes: 4,
            flags: 0);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Write64(
        nint self,
        ulong address,
        ulong value,
        uint flush,
        uint flags)
    {
        RecordMemoryWrite(
            self: self,
            address: address,
            value: value,
            bytes: 8,
            flags: flags);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void WaitValue32(
        nint self,
        ulong address,
        uint comparison,
        ulong reference)
    {
        RecordMemoryWait(
            self: self,
            address: address,
            comparison: comparison,
            reference: reference,
            bytes: 4);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void WaitValue64(
        nint self,
        ulong address,
        uint comparison,
        ulong reference)
    {
        RecordMemoryWait(
            self: self,
            address: address,
            comparison: comparison,
            reference: reference,
            bytes: 8);
    }

    private static void RegisterCommandMemoryMethods(
        nint* table,
        bool newer)
    {
        var shift = newer
            ? 2
            : 0;

        table[69 + shift] =
            (nint)(delegate* unmanaged[Stdcall]<nint, ulong, uint, uint, uint, void>)&Write32;

        table[70 + shift] =
            (nint)(delegate* unmanaged[Stdcall]<nint, ulong, ulong, uint, uint, void>)&Write64;

        table[71 + shift] =
            (nint)(delegate* unmanaged[Stdcall]<nint, ulong, uint, ulong, void>)&WaitValue32;

        table[72 + shift] =
            (nint)(delegate* unmanaged[Stdcall]<nint, ulong, uint, ulong, void>)&WaitValue64;

        // InitializeTables constructs both queue tables before building either list.
        RegisterPageMappingMethods(newer: newer);
    }

    private static void ValidateCommandMemoryRegistration()
    {
        ValidatePageMappingRegistration();

        for (var slot = 69; slot <= 72; slot++)
        {
            var old = ((nint*)_listOld)[slot];

            if (old == MissingAddress(index: slot) || ((nint*)_listNew)[slot + 2] != old)
            {
                throw new InvalidOperationException(message: $"Command memory ABI registration failed at slot {slot}.");
            }
        }
    }

    private static string? CommandMemoryStatus(
        string kind,
        int slot)
    {
        return (kind == "list-old" && slot is >= 69 and <= 72) || (kind == "list-new" && slot is >= 71 and <= 74)
            ? "registered-segmented-sync"
            : null;
    }

    private static bool HasCommandMemory(
        nint list)
    {
        return CommandStates.TryGetValue(
                key: list,
                value: out var state)
            && state.MemoryBoundaries.Count != 0;
    }

    private static void AwaitCommandMemory(
        MemoryWait wait,
        nint queue = 0,
        nint list = 0,
        int segmentIndex = -1,
        RecordedCommandState? recordingState = null)
    {
        using var stageTiming = BeginTiming(stage: GraphicsStage.GuestWait);

        TraceCommandDependency(
            kind: CommandDependencyEvent.WaitEntered,
            queue: queue,
            list: list,
            segment: segmentIndex,
            address: wait.Address,
            value: wait.Reference,
            bytes: wait.Bytes,
            flags: wait.Comparison);

        var started = Stopwatch.GetTimestamp();
        var wake = GetCommandMemoryWakeBucket(address: wait.Address);

        SetAsyncQueueMemoryWait(
            address: wait.Address,
            list: list,
            segment: segmentIndex,
            reference: wait.Reference,
            comparison: wait.Comparison,
            bytes: wait.Bytes);

        var reportedSlow = false;

        for (;;)
        {
            var version = Volatile.Read(location: ref wake.Version);

            if (!TryReadMemory(
                    address: wait.Address,
                    bytes: wait.Bytes,
                    value: out var value))
            {
                Environment.FailFast(message: $"[graphics] Unmapped command memory wait: 0x{wait.Address:X}.");
            }

            if (CompareMemory(
                    value: value,
                    reference: wait.Reference,
                    comparison: wait.Comparison,
                    bytes: wait.Bytes))
            {
                RecordGuestWait(ticks: Stopwatch.GetTimestamp() - started);

                TraceCommandDependency(
                    kind: CommandDependencyEvent.WaitSatisfied,
                    queue: queue,
                    list: list,
                    segment: segmentIndex,
                    address: wait.Address,
                    value: value,
                    bytes: wait.Bytes,
                    flags: wait.Comparison);

                SetAsyncQueueMemoryWait(
                    address: 0,
                    list: 0,
                    segment: -1,
                    reference: 0,
                    comparison: 0,
                    bytes: 0);

                return;
            }

            var elapsed = Stopwatch.GetElapsedTime(startingTimestamp: started)
                .TotalMilliseconds;

            if (!reportedSlow && elapsed >= 1000)
            {
                reportedSlow = true;

                var count = Interlocked.Increment(location: ref _slowDependencyWaits);

                if (FullDependencyStallTrace || count <= 4 || (count & (count - 1)) == 0)
                {
                    Console.Error.WriteLine(
                        value: $"[graphics] IRX-DEPENDENCY-STALL elapsedMs={elapsed:F0}; "
                        + $"count={count}; queue=0x{queue:X}; address=0x{wait.Address:X}; "
                        + $"reference=0x{wait.Reference:X}; current=0x{value:X}.");
                }

                if (FullDependencyStallTrace && CommandDependencyHistory != null)
                {
                    ReportCommandDependencyFailure(
                        wait: wait,
                        queue: queue,
                        list: list,
                        segment: segmentIndex,
                        value: value,
                        recordingState: recordingState);
                }
            }

            if (elapsed >= MemoryWaitTimeoutMilliseconds)
            {
                ReportCommandDependencyFailure(
                    wait: wait,
                    queue: queue,
                    list: list,
                    segment: segmentIndex,
                    value: value,
                    recordingState: recordingState);

                // The diagnostic scan and console I/O can take time. A real producer may
                // publish while the snapshot is being written. Recheck actual memory.
                if (!TryReadMemory(
                        address: wait.Address,
                        bytes: wait.Bytes,
                        value: out var finalValue))
                {
                    Environment.FailFast(message: $"[graphics] Unmapped command memory wait: 0x{wait.Address:X}.");
                }

                if (CompareMemory(
                        value: finalValue,
                        reference: wait.Reference,
                        comparison: wait.Comparison,
                        bytes: wait.Bytes))
                {
                    RecordGuestWait(ticks: Stopwatch.GetTimestamp() - started);

                    TraceCommandDependency(
                        kind: CommandDependencyEvent.WaitSatisfied,
                        queue: queue,
                        list: list,
                        segment: segmentIndex,
                        address: wait.Address,
                        value: finalValue,
                        bytes: wait.Bytes,
                        flags: wait.Comparison);

                    SetAsyncQueueMemoryWait(
                        address: 0,
                        list: 0,
                        segment: -1,
                        reference: 0,
                        comparison: 0,
                        bytes: 0);

                    return;
                }

                Environment.FailFast(
                    message:
                    $"[graphics] Command memory wait timed out: address=0x{wait.Address:X}, comparison={wait.Comparison}, reference=0x{wait.Reference:X}, current=0x{finalValue:X}. Producer dependency unresolved.");
            }

            WaitForCommandMemoryPublication(
                bucket: wake,
                observed: version);
        }
    }

    private static void WaitForHostCompletion(
        nint queue)
    {
        using var completion = new HostCompletionFence();

        completion.Wait(queue: queue);
    }

    private static bool SubmitWithCommandMemory(
        nint queue,
        nint list,
        nint hostList,
        Action<int>? retireCompletedPrefix = null,
        int priorListCount = 0)
    {
        _ = CommandStates.TryGetValue(
            key: list,
            value: out var state);

        return SubmitCapturedCommandMemory(
            queue: queue,
            list: list,
            hostList: hostList,
            state: state,
            retireCompletedPrefix: retireCompletedPrefix,
            priorListCount: priorListCount);
    }

    private static bool SubmitCapturedCommandMemory(
        nint queue,
        nint list,
        nint hostList,
        RecordedCommandState? state,
        Action<int>? retireCompletedPrefix = null,
        int priorListCount = 0)
    {
        using var stageTiming = BeginTiming(stage: GraphicsStage.SegmentedSubmit);

        var attachmentWrites = state?.AttachmentWrites;
        var nextAttachmentWrite = 0;
        var segmentIndex = 0;

        if (state is not null && state.MemoryBoundaries.Count != 0)
        {
            using var completion = new HostCompletionFence();

            using var ordered = EnableOrderedTextureUploads
                && !EnableColorFlow
                && !EnableInputColorTrace
                && !EnableTextureIntermediatePreview
                && !EnableGuestPreviewWindow
                    ? new OrderedTextureUploads(
                        queue: queue,
                        batchIndependentUploads: EnableBatchedTextureUploads)
                    : null;

            MeshStencilPreparation? pendingDiagnosticMesh = null;

            var omitPendingMesh = false;

            foreach (var boundary in state.MemoryBoundaries)
            {
                ordered?.SubmitBeforeConsumer();

                var segment = boundary.Host;

                if (omitPendingMesh)
                {
                    if (!boundary.MeshComplete
                        || segment == 0
                        || segmentIndex == 0
                        || state.MemoryBoundaries[index: segmentIndex - 1].MeshPreparation is null
                        || boundary.MeshPreparation != null
                        || HasDeferredDraw(boundary: boundary)
                        || boundary.Write.HasValue
                        || boundary.Wait.HasValue
                        || boundary.Copy.HasValue
                        || boundary.Compute != null
                        || boundary.EntityMaskInput != null
                        || (attachmentWrites != null
                            && nextAttachmentWrite < attachmentWrites.Count
                            && attachmentWrites[index: nextAttachmentWrite].SegmentIndex <= segmentIndex))
                    {
                        Environment.FailFast(message: "[graphics] Cannot omit a non-isolated mesh segment.");
                    }

                    segment = 0;
                }

                if (IsSkippedDeferredDrawCompletion(boundary: boundary))
                {
                    // The preparation/completion pair owns only its isolated native draw.
                    // Reject malformed or mixed boundaries rather than losing unrelated work.
                    if (segment == 0
                        || segmentIndex == 0
                        || !IsMatchingDeferredDrawPair(
                            preparation: state.MemoryBoundaries[index: segmentIndex - 1],
                            completion: boundary)
                        || (attachmentWrites != null
                            && nextAttachmentWrite < attachmentWrites.Count
                            && attachmentWrites[index: nextAttachmentWrite].SegmentIndex <= segmentIndex))
                    {
                        Environment.FailFast(message: "[graphics] Cannot skip a non-isolated deferred draw segment.");
                    }

                    segment = 0;
                }

                if (segment != 0)
                {
                    ((delegate* unmanaged[Stdcall]<nint, uint, nint*, void>)Slot(
                        value: queue,
                        index: HostExecuteCommandListsSlot))(
                        queue,
                        1,
                        &segment);
                }

                var fenceStage = (segment != 0, ordered?.HasPendingUploads == true,
                        ordered?.HasPendingLutDispatch == true, boundary.IsScalarMemoryBoundary)
                    switch
                    {
                        (true, var _, var _, var _) => GraphicsStage.SegmentFenceWait,
                        (var _, true, var _, var _) => GraphicsStage.UploadFenceWait,
                        (var _, var _, true, var _) => GraphicsStage.LutDispatchFenceWait,
                        (var _, var _, var _, true) => GraphicsStage.StateOnlyMemoryFenceWait,
                        var _ => GraphicsStage.EmptyPreparationFenceWait
                    };

                // Every preceding scalar-only boundary has completed its native
                // work, then performs only CPU memory publication/comparison. On
                // the async FIFO lane, a consecutive empty scalar/preparation
                // segment without ordered uploads has no new GPU work to fence.
                var reuseCompletedFence = AsyncQueueSchedulingEnabled
                    && segmentIndex > 0
                    && segment == 0
                    && ordered?.HasPendingUploads != true
                    && ordered?.HasPendingLutDispatch != true
                    && IsIsolatedScalarBoundary(boundary: state.MemoryBoundaries[index: segmentIndex - 1])
                    && (attachmentWrites == null
                        || nextAttachmentWrite >= attachmentWrites.Count
                        || attachmentWrites[index: nextAttachmentWrite].SegmentIndex > segmentIndex);

                if (!reuseCompletedFence)
                {
                    using (BeginTiming(stage: fenceStage))
                    {
                        completion.Wait(queue: queue);
                    }
                }

                MarkSubmittedAttachmentWrites(
                    queue: queue,
                    attachmentWrites: attachmentWrites,
                    segmentIndex: segmentIndex++,
                    nextAttachmentWrite: ref nextAttachmentWrite);

                ordered?.CompleteAfterFence();

                // The first real fence of this list also covers every preceding
                // list on this lane. Retire that prefix before a guest wait can
                // block the current list. Its own recording remains leased.
                if (segmentIndex == 1 && priorListCount != 0 && !reuseCompletedFence)
                {
                    retireCompletedPrefix?.Invoke(obj: priorListCount);
                }

                if (boundary.Write is { } write)
                {
                    PublishCommandWrite(
                        queue: queue,
                        write: write,
                        list: list,
                        segmentIndex: segmentIndex - 1);
                }

                if (boundary.Copy is { } copy)
                {
                    ExecuteDeferredCopy(
                        copy: copy,
                        queue: queue);
                }

                if (boundary.Wait is { } wait)
                {
                    AwaitCommandMemory(
                        wait: wait,
                        queue: queue,
                        list: list,
                        segmentIndex: segmentIndex - 1,
                        recordingState: state);
                }

                if (HasDeferredDraw(boundary: boundary))
                {
                    ExecuteRecoverableDrawBoundary(
                        queue: queue,
                        boundary: boundary,
                        ordered: ordered);
                }

                if (boundary.Compute is { } compute)
                {
                    try
                    {
                        ExecuteColorLutCompute(
                            queue: queue,
                            boundary: compute,
                            ordered: EnableOrderedLutDispatch
                                ? ordered
                                : null);
                    }
                    catch (Exception exception)
                    {
                        Environment.FailFast(
                            message: $"[graphics] R17 compute submission failed: {exception.Message}",
                            exception: exception);
                    }
                }

                // All isolated deferred draw preparation/completion is handled by the shared router.

                if (boundary.EntityMaskInput is { } entityMaskInput)
                {
                    PrepareEntityMaskInput(
                        queue: queue,
                        input: entityMaskInput,
                        ordered: ordered);
                }

                if (boundary.MeshPreparation is { } meshPreparation)
                {
                    try
                    {
                        PrepareMeshStencil(
                            queue: queue,
                            preparation: meshPreparation);

                        pendingDiagnosticMesh = meshPreparation;
                    }
                    catch (MeshInputUnavailable unavailable)
                    {
                        if (!TryOmitUnavailableProducer(
                                family: "MeshStencilPreparation",
                                reason: unavailable.Message))
                        {
                            Environment.FailFast(
                                message: $"[graphics] Mesh stencil preparation failed: {unavailable.Message}",
                                exception: unavailable);
                        }

                        pendingDiagnosticMesh = null;
                        omitPendingMesh = true;
                    }
                    catch (Exception exception)
                    {
                        Environment.FailFast(
                            message: $"[graphics] Mesh stencil preparation failed: {exception.Message}",
                            exception: exception);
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
                        MarkCompletedDiagnosticMesh(
                            queue: queue,
                            mesh: mesh);

                        pendingDiagnosticMesh = null;
                    }

                    Console.Error.WriteLine(
                        value: "[graphics] Mesh stencil GPU fence completed (diagnostic dispatch).");
                }

                // No deferred draw is submitted outside the shared isolated-draw router.
            }

            if (omitPendingMesh)
            {
                Environment.FailFast(message: "[graphics] Omitted mesh preparation has no completion boundary.");
            }
        }

        ((delegate* unmanaged[Stdcall]<nint, uint, nint*, void>)Slot(
            value: queue,
            index: HostExecuteCommandListsSlot))(
            queue,
            1,
            &hostList);

        // Publication is used as completed texture authority, not merely as
        // submission provenance. In particular, another async lane may inspect it.
        if (attachmentWrites != null && nextAttachmentWrite < attachmentWrites.Count)
        {
            WaitForHostCompletion(queue: queue);

            MarkSubmittedAttachmentWrites(
                queue: queue,
                attachmentWrites: attachmentWrites,
                segmentIndex: segmentIndex,
                nextAttachmentWrite: ref nextAttachmentWrite);

            return true;
        }

        return false;
    }

    private static bool IsIsolatedScalarBoundary(
        in MemoryBoundary boundary)
    {
        return boundary.IsScalarMemoryBoundary
            && !boundary.Copy.HasValue
            && !HasDeferredDraw(boundary: boundary)
            && boundary.Compute is null
            && boundary.EntityMaskInput is null
            && boundary.MeshPreparation is null
            && !boundary.MeshComplete;
    }

    private static void MarkSubmittedAttachmentWrites(
        nint queue,
        List<AttachmentWrite>? attachmentWrites,
        int segmentIndex,
        ref int nextAttachmentWrite)
    {
        while (attachmentWrites != null
               && nextAttachmentWrite < attachmentWrites.Count
               && attachmentWrites[index: nextAttachmentWrite].SegmentIndex == segmentIndex)
        {
            var write = attachmentWrites[index: nextAttachmentWrite];

            if (write.DepthStencilPlanes != 0)
            {
                PublishDepthStencilPlanes(
                    target: write.Resource,
                    queue: queue,
                    planes: write.DepthStencilPlanes,
                    completeCoverage: write.CompleteCoverage);
            }
            else if (write.SubresourceCount == 0)
            {
                MarkGpuWrite(
                    resource: write.Resource,
                    queue: queue);
            }
            else
            {
                MarkSubmittedColorSubresources(
                    queue: queue,
                    write: write);
            }

            nextAttachmentWrite++;
        }
    }

    private static void PublishCommandWrite(
        nint queue,
        MemoryWrite write,
        nint list = 0,
        int segmentIndex = -1)
    {
        using var stageTiming = BeginTiming(stage: GraphicsStage.PublishWrite);

        TraceCommandDependency(
            kind: CommandDependencyEvent.WriteEntered,
            queue: queue,
            list: list,
            segment: segmentIndex,
            address: write.Address,
            value: write.Value,
            bytes: write.Bytes,
            flags: write.Flags);

        var value = write.Value;

        switch (write.Bytes)
        {
            case MemoryScalar64Bytes when write.Flags == MemoryWriteGpuTimestampFlag:

            {
                using var calibrationTiming = BeginTiming(stage: GraphicsStage.ClockCalibration);

                ulong gpu = 0, cpu = 0;

                // ID3D12CommandQueue::GetClockCalibration is slot 17.
                var resultCode =
                    ((delegate* unmanaged[Stdcall]<nint, ulong*, ulong*, int>)Slot(
                        value: queue,
                        index: QueueClockCalibrationSlot))(
                        queue,
                        &gpu,
                        &cpu);

                if (resultCode < 0)
                {
                    Environment.FailFast(message: $"[graphics] GPU clock calibration failed: 0x{resultCode:X8}.");
                }

                value = gpu;

                break;
            }

            case MemoryScalar64Bytes when write.Flags == MemoryWriteCpuTimestampFlag:

                value = (ulong)Stopwatch.GetTimestamp();

                break;
        }

        using (BeginTiming(stage: GraphicsStage.MemoryPublication))
        {
            PublishMemory(
                address: write.Address,
                value: value,
                bytes: write.Bytes);
        }

        TraceCommandDependency(
            kind: CommandDependencyEvent.WritePublished,
            queue: queue,
            list: list,
            segment: segmentIndex,
            address: write.Address,
            value: value,
            bytes: write.Bytes,
            flags: write.Flags);
    }

    private static void VerifyCommandMemoryComparisonContracts()
    {
        if (CompareMemory(
                value: 0,
                reference: 0xD3C,
                comparison: 7,
                bytes: 8)
            || !CompareMemory(
                value: 0xD3C,
                reference: 0xD3C,
                comparison: 7,
                bytes: 8)
            || !CompareMemory(
                value: ulong.MaxValue,
                reference: 0xD3C,
                comparison: 7,
                bytes: 8)
            || CompareMemory(
                value: 0x100000000,
                reference: 1,
                comparison: 7,
                bytes: 4)
            || !CompareMemory(
                value: 0x100000001,
                reference: 1,
                comparison: 7,
                bytes: 4)
            || !CompareMemory(
                value: 0x80000000,
                reference: 0x7FFFFFFF,
                comparison: 7,
                bytes: 4))
        {
            throw new InvalidOperationException(message: "Command memory unsigned comparison contract failed.");
        }
    }

    private static void VerifyCommandMemoryAbi()
    {
        VerifyCommandMemoryWakeContracts();
        VerifyCommandMemoryComparisonContracts();
        ValidateCommandMemoryRegistration();

        VerifyPageMappingPlan();

        VerifyTextureTexturePlan();

        var list = (nint)NativeMemory.AllocZeroed(byteCount: 0x980);

        try
        {
            ((GraphicsObjectHeader*)list)->Table = _listNew;

            LiveObjects[key: list] = _listNew;

            var table = (nint*)_listNew;
            var target = 0xAABBCCDDEEFF0011;
            var address = (ulong)&target;
            var wait = (delegate* unmanaged[Stdcall]<nint, ulong, uint, ulong, void>)table[73];

            wait(
                list,
                address,
                3,
                0xEEFF0011);

            var write = (delegate* unmanaged[Stdcall]<nint, ulong, uint, uint, uint, void>)table[71];

            write(
                list,
                address,
                0x12345678,
                0,
                0);

            var wide = (delegate* unmanaged[Stdcall]<nint, ulong, ulong, uint, uint, void>)table[72];

            wide(
                list,
                address,
                42,
                0,
                0);

            wait(
                list,
                address,
                3,
                42);

            var state = StateFor(self: list);

            if (target != 0xAABBCCDDEEFF0011
                || state.MemoryBoundaries.Count != 4
                || state.MemoryBoundaries[index: 0].Wait == null
                || state.MemoryBoundaries[index: 1].Write?.Bytes != 4
                || state.MemoryBoundaries[index: 2].Write?.Value != 42
                || state.MemoryBoundaries[index: 3].Wait?.Reference != 42
                || state.MemoryBoundaries[index: 3].IsDrawPreparation
                || !CompareMemory(
                    value: target,
                    reference: 0xEEFF0011,
                    comparison: 3,
                    bytes: 4)
                || CompareMemory(
                    value: target,
                    reference: 0xEEFF0011,
                    comparison: 3,
                    bytes: 8)
                || !TryReadMemory(
                    address: address,
                    bytes: 8,
                    value: out var read)
                || read != target)
            {
                throw new InvalidOperationException(message: "Command memory recording ABI failed.");
            }

            PublishMemory(
                address: address,
                value: 0x12345678,
                bytes: 4);

            if (target != 0xAABBCCDD12345678)
            {
                throw new InvalidOperationException(message: "Command memory write width failed.");
            }

            VerifyVertexFetchBoundaryRecording(
                list: list,
                state: state);

            ReleaseCommandState(self: list);

            if (HasCommandMemory(list: list))
            {
                throw new InvalidOperationException(message: "Command memory reset cleanup failed.");
            }
        }
        finally
        {
            ReleaseCommandState(self: list);

            _ = LiveObjects.TryRemove(
                key: list,
                value: out var _);

            NativeMemory.Free(ptr: (void*)list);
        }

        Console.WriteLine(value: "[graphics-probe] Command memory write/wait ABI passed (CPU synthetic checks only).");
    }
}
