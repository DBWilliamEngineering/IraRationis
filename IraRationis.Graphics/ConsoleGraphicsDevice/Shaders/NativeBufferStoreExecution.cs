// /*
//  * @file NativeBufferStoreExecution.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\NativeBufferStoreExecution.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file NativeBufferStoreExecution.cs
 * @description Resolves typed and raw buffer initialization and publishes its exact writes in guest queue order.
 * @author Damon William
 * @date 2026-12-04
 */

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.RootSignatures;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Compute.Models;
using TerraFX.Interop.DirectX;
using MappedBackingRun = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const string OwnedBufferStoreBacking = "owned";

    private const int ZeroFillChunkBytes = 64 * 1024;

    private const uint PlacedBufferStoreUavKind = 71;

    private const int PlacedBufferStoreViewBytes = 64;

    private const int PlacedBufferStoreResourceBytes = 56;

    private const int PlacedBufferStoreAddressOffset = 40;

    private const int BufferStorePatternWords = 256;

    private static readonly uint[] BufferStoreZeroes = new uint[ZeroFillChunkBytes / sizeof(uint)];

    private static readonly ConditionalWeakTable<ComputePipelineState, StrongBox<NativeBufferStorePlan?>>
        BufferStorePlans = new();
    private static readonly ConditionalWeakTable<ComputeShaderContainer, StrongBox<NativeBufferStorePlan?>>
        BufferStoreShaderPlans = new();

    private static NativeBufferStorePlan? PrepareNativeBufferStore(
        ComputePipelineState pipeline)
    {
        if (!IsRootSignature(value: pipeline.Root)
            || pipeline.Shader.Bytes.Length > NativeBufferStoreCompiler.MaximumContainerBytes)
        {
            return null;
        }

        var decoded = BufferStoreShaderPlans.GetValue(
            key: pipeline.Shader,
            createValueCallback: static shader =>
                new StrongBox<NativeBufferStorePlan?>(
                    value: NativeBufferStoreCompiler.Translate(container: shader.Bytes)));

        return decoded.Value is { } plan
            && MatchesBufferStoreRoot(
                plan: plan,
                root: RootSignatureBlob(value: pipeline.Root))
                ? plan
                : null;
    }

    private static bool MatchesBufferStoreRoot(
        NativeBufferStorePlan plan,
        ReadOnlySpan<byte> root)
    {
        if (!plan.RecordStores.IsDefault || plan.FixedIndexedGroupWidth != 0 || plan.RelocatedScalarTable)
        {
            return plan.Output.TableDword % 8 == 0
                && RootDescriptorResolver.MatchesComputeTableCoordinate(root, kind: 1,
                    register: plan.Output.Register, slot: plan.Output.Slot,
                    index: plan.Output.TableDword / 8);
        }

        // RTS0 validates the argument slots. The native binding supplies the console table byte offset.
        return RootDescriptorResolver.HasSingleComputeUavTable(
            blob: root,
            tableSlot: plan.Output.Slot,
            constantSlot: plan.Indexed
                ? NativeBufferStorePlan.CountRootSlot
                : null);
    }

    private static bool TryRecordNativeBufferStore(
        nint list,
        RecordedCommandState state,
        ComputePipelineState pipeline,
        uint groupsX,
        uint groupsY,
        uint groupsZ,
        uint flags,
        out bool recognized,
        IndirectDispatchSource? indirect = null)
    {
        var preparation = BufferStorePlans.GetValue(
            key: pipeline,
            createValueCallback: static metadata =>
                new StrongBox<NativeBufferStorePlan?>(value: PrepareNativeBufferStore(pipeline: metadata)));

        recognized = preparation.Value.HasValue;

        if (preparation.Value is not { } plan)
        {
            return false;
        }

        // Segment creation retains the allocator/list type. Guest root and pipeline state is
        // recorded in RecordedCommandState, not forwarded to the host command list.
        var listType = *(uint*)(list + 0x10);

        if (_host == null || Host(value: list) == 0 || !IsBufferStoreCommandList(listType: listType) || flags != 0)
        {
            return RejectColorLutDispatch(
                reason: $"native buffer store command list or flags; type={listType}; flags=0x{flags:X}");
        }

        if (state.Compute.Signature != pipeline.Root
            || (!plan.RelocatedScalarTable && plan.RecordStores.IsDefault && plan.FixedIndexedGroupWidth == 0
                && (state.Compute.Views.Count != 0 || state.Compute.Tables.Count != 1))
            || state.MemoryBoundaries.Count >= MaximumMemoryOperations
            || !state.Compute.Tables.TryGetValue(
                key: plan.Output.Slot,
                value: out var table))
        {
            return RejectColorLutDispatch(reason: "native buffer store root table or boundary budget");
        }

        var count = 0U;

        if (plan.FixedIndexedGroupWidth != 0)
        {
            count = plan.Output.ShapeOrStride;
        }
        else if (plan.RecordStores.IsDefault && !plan.RelocatedScalarTable
            && !TryReadBufferStoreCount(
                state: state.Compute,
                indexed: plan.Indexed,
                count: out count))
        {
            return RejectColorLutDispatch(reason: "native buffer store inline scalar missing or unwritten");
        }

        if (!TryBufferInitializationHandle(
                table: table,
                binding: plan.Output,
                handle: out var handle))
        {
            return RejectColorLutDispatch(reason: "native buffer store descriptor table address");
        }

        if (!TryResolveNativeBufferStoreTarget(
                handle: handle,
                plan: plan,
                view: out var view))
        {
            return RejectColorLutDispatch(
                reason: $"native buffer store UAV refused: shader={pipeline.Hash}; "
                + $"typed={plan.Typed}; indexed={plan.Indexed}; strided={plan.Strided}; "
                + $"nativeStride={plan.Output.ShapeOrStride}; offset={plan.ByteOffset}; "
                + $"{DescribeBufferStoreUav(handle: handle)}");
        }

        int words;

        if (indirect.HasValue)
        {
            // Unknown group count until ordered execution. Prove the complete view,
            // then publish only the prefix/strided records admitted by the live packet.
            words = view.Bytes / sizeof(uint);

            if (words <= 0)
            {
                return RejectColorLutDispatch(reason: "indirect buffer store empty view");
            }
        }
        else if (!plan.TryGetWriteWords(
                     groupsX: groupsX,
                     groupsY: groupsY,
                     groupsZ: groupsZ,
                     elementCount: count,
                     viewWords: view.Bytes / sizeof(uint),
                     writeWords: out words))
        {
            return RejectColorLutDispatch(
                reason: $"native buffer store geometry or extent; groups={groupsX}x{groupsY}x{groupsZ}; "
                + $"scalar={count}; viewBytes={view.Bytes}; strided={plan.Strided}");
        }

        if (words == 0)
        {
            Interlocked.Increment(location: ref _dispatches);

            return true;
        }

        if (!TrySnapshotBufferStoreBacking(
                view: view,
                words: words,
                kind: out var backingKind,
                backing: out var backing))
        {
            return RejectColorLutDispatch(reason: "native buffer store requires writable CPU backing");
        }

        if (view.Resource != 0)
        {
            state.RetainObject(value: view.Resource);
        }

        if (indirect is { } source)
        {
            state.RetainObject(value: source.Resource);

            if (source.CountSource is { } countSource)
            {
                state.RetainObject(value: countSource.Resource);
            }
        }

        var operation = new NativeBufferStoreBoundary(
            Target: view,
            Plan: plan,
            WordCount: words,
            BackingKind: backingKind,
            Backing: backing,
            StoreCount: plan.Strided
                ? groupsX * plan.StoreGroupWidth
                : 0,
            StrideWords: plan.Strided
                ? count / sizeof(uint)
                : 0,
            Indirect: indirect,
            InlineScalar: count,
            GroupsX: groupsX,
            GpuCandidate: pipeline.Extensions == 0 && CanExecuteDirectCompute(list));

        SealMemoryBoundary(
            self: list,
            state: state,
            write: null,
            wait: null,
            copy: new DeferredCopy(
                Destination: 0,
                Source: 0,
                Size: 0,
                BufferStore: operation));

        TraceGraphicsSuccess(
            message: $"[graphics] IRX-BUFFER-STORE RECORDED: shader={pipeline.Hash}; typed={plan.Typed}; "
            + $"indexed={plan.Indexed}; strided={plan.Strided}; scalar={count}; words={words}; "
            + $"placed={view.Resource == 0}; backing={backingKind}.");

        return true;
    }

    private static bool TryReadBufferStoreCount(
        RecordedRootState state,
        bool indexed,
        out uint count)
    {
        count = 0;

        if (!indexed)
        {
            return state.Constants.Count == 0;
        }

        return state.Constants.Count == 1
            && state.TryGetFirstConstant(
                slot: NativeBufferStorePlan.CountRootSlot,
                value: out count);
    }

    private static bool TryResolveNativeBufferStoreTarget(
        ulong handle,
        NativeBufferStorePlan plan,
        out CpuBufferView view)
    {
        var typedFormat = plan.Typed
            ? DXGI_FORMAT.DXGI_FORMAT_R32_UINT
            : (DXGI_FORMAT?)null;

        var scalarRaw = !plan.Typed && !plan.Indexed && !plan.Strided;

        var structureStride = (scalarRaw || plan.FixedIndexedGroupWidth != 0) && plan.Output.ShapeOrStride != 1
            ? plan.Output.ShapeOrStride
            : 0U;

        var firstRecordBytes = scalarRaw
            ? plan.ByteOffset + (uint)plan.WordsPerStore * sizeof(uint)
            : 0U;
        if (!plan.RecordStores.IsDefault && scalarRaw && !plan.TryGetRecordExtent(out firstRecordBytes))
        {
            view = default;
            return false;
        }

        return TryResolveCpuBufferView(
                handle: handle,
                structureStride: structureStride,
                allowedAdditionalFlags: ObservedCpuUavAdditionalFlag,
                view: out view,
                typedFormat: typedFormat,
                firstRecordBytes: firstRecordBytes)
            || TryResolvePlacedBufferStoreTarget(
                handle: handle,
                typed: plan.Typed,
                view: out view,
                structureStride: structureStride,
                firstRecordBytes: firstRecordBytes);
    }

    // Refusal-only diagnostics: preserve the live token and view shape for every failed dispatch,
    // including concurrent failures after the first full capture has already been taken.
    private static string DescribeBufferStoreUav(
        ulong handle)
    {
        if (!TryReadMappingRecord(
                address: handle,
                result: out DescriptorToken token)
            || token.Tag != DescriptorTag)
        {
            return $"handle=0x{handle:X}; invalid token";
        }

        DescriptorMetadata? metadata;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(
                key: token.Id,
                value: out metadata);
        }

        if (metadata is not { Description: { Length: >= RawCoalescingViewBytes } bytes })
        {
            return $"handle=0x{handle:X}; token={token.Id}; kind={token.Kind}; metadata unavailable";
        }

        var descriptor = MemoryMarshal.Read<D3D12_UNORDERED_ACCESS_VIEW_DESC>(source: bytes);
        var buffer = descriptor.Anonymous.Buffer;

        return $"handle=0x{handle:X}; token={token.Id}; kind={token.Kind}; resource=0x{metadata.Resource:X}; "
            + $"generation={metadata.ResourceGeneration}; format={descriptor.Format}; dimension={descriptor.ViewDimension}; "
            + $"first={buffer.FirstElement}; elements={buffer.NumElements}; stride={buffer.StructureByteStride}; "
            + $"flags={buffer.Flags}; counterOffset={buffer.CounterOffsetInBytes}; counter=0x{metadata.Counter:X}";
    }

    private static bool IsBufferStoreCommandList(
        uint listType)
    {
        return listType == (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT
            || listType == (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_COMPUTE;
    }

    private static bool TryResolvePlacedBufferStoreTarget(
        ulong handle,
        bool typed,
        out CpuBufferView view,
        uint structureStride = 0,
        uint firstRecordBytes = 0)
    {
        view = default(CpuBufferView);

        if (!TryReadMappingRecord(
                address: handle,
                result: out DescriptorToken token)
            || token.Tag != DescriptorTag
            || token.Kind != PlacedBufferStoreUavKind)
        {
            return false;
        }

        DescriptorMetadata? metadata;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(
                key: token.Id,
                value: out metadata);
        }

        if (metadata is not
            {
                Kind: PlacedBufferStoreUavKind, Resource: 0, Counter: 0, ResourceGeneration: 0,
                Description: { Length: PlacedBufferStoreViewBytes } description,
                Extra: { Length: PlacedBufferStoreResourceBytes } backing
            })
        {
            return false;
        }

        var uav = MemoryMarshal.Read<D3D12_UNORDERED_ACCESS_VIEW_DESC>(source: description);
        var resource = MemoryMarshal.Read<ResourceDescription>(source: backing);

        var address = BinaryPrimitives.ReadUInt64LittleEndian(
            source: description.AsSpan(start: PlacedBufferStoreAddressOffset));

        var format = typed
            ? DXGI_FORMAT.DXGI_FORMAT_R32_UINT
            : (DXGI_FORMAT?)null;

        if (!CpuBufferUavLayout.TryNormalize(
                view: uav,
                resource: resource,
                address: address,
                structureStride: structureStride,
                typedFormat: format,
                allowedAdditionalFlags: ObservedCpuUavAdditionalFlag,
                firstRecordBytes: firstRecordBytes,
                start: out var start,
                bytes: out var length))
        {
            return false;
        }

        view = new CpuBufferView(
            Handle: handle,
            Token: token.Id,
            Resource: 0,
            Generation: 0,
            Address: start,
            Bytes: length);

        return true;
    }

    private static bool TrySnapshotBufferStoreBacking(
        in CpuBufferView view,
        int words,
        out string kind,
        out ImmutableArray<MappedBackingRun> backing)
    {
        kind = string.Empty;
        backing = default(ImmutableArray<MappedBackingRun>);
        var size = (ulong)words * sizeof(uint);

        if (!DescriptorRange(
                address: view.Address,
                size: size,
                writable: true))
        {
            return false;
        }

        if (view.Resource != 0 && HasOwnedTextureBacking(resource: (ResourceObject*)view.Resource))
        {
            kind = OwnedBufferStoreBacking;

            return true;
        }

        if (_describeTextureMappedBackingPair is not { } describe)
        {
            return false;
        }

        (var source, var _) = describe(
            arg1: view.Address,
            arg2: size,
            arg3: view.Address,
            arg4: size);

        if (source.Status != PrivateTransferBacking
            && (source.Status != MappedTransferBacking
                || !CoversBacking(
                    runs: source.Runs,
                    bytes: size)))
        {
            return false;
        }

        // Placed descriptors have no retained resource object. Require both virtual and
        // physical exclusion proofs for mapped stores; private backing retains its existing contract.
        if (view.Resource == 0)
        {
            lock (GpuWritableBackingGate)
            {
                var overlapsGpuHistory = HasGpuWritableBackingOverlap(
                    address: view.Address,
                    bytes: size);

                var physicalAllowed = source.Status == PrivateTransferBacking
                    || (!_gpuWritableBackingHistoryIncomplete
                        && !overlapsGpuHistory
                        && TryUseMappedBufferAuthority(
                            address: view.Address,
                            bytes: size,
                            runs: source.Runs));

                if (_gpuWritableBackingHistoryIncomplete || overlapsGpuHistory || !physicalAllowed)
                {
                    Console.Error.WriteLine(
                        value: $"[graphics] Placed buffer store backing refused: status={source.Status}; "
                        + $"address=0x{view.Address:X}; bytes={size}; "
                        + $"historyIncomplete={_gpuWritableBackingHistoryIncomplete}; overlap={overlapsGpuHistory}; "
                        + $"physicalAllowed={physicalAllowed}; physicalHistoryIncomplete={_mappedGpuReservationHistoryIncomplete}.");

                    return false;
                }
            }
        }

        kind = source.Status;
        backing = source.Runs;

        return true;
    }

    private static void ExecuteNativeBufferStore(
        nint queue,
        NativeBufferStoreBoundary operation)
    {
        if (operation.Indirect is { MaximumCount: > 1 } source)
        {
            // All packets are captured before any UAV publication. Invalid geometry
            // cannot partially execute a batch. Each packet revalidates target backing.
            lock (HostResourceGate)
            {
                var packets = ReadIndirectDispatchBatch(source: source);

                for (var index = 0; index < packets.Length; index += 3)
                {
                    var dimensions = packets.AsSpan(
                        start: index,
                        length: 3);

                    if (!dimensions.Contains(value: 0U)
                        && !operation.Plan.TryGetWriteWords(
                            groupsX: dimensions[index: 0],
                            groupsY: dimensions[index: 1],
                            groupsZ: dimensions[index: 2],
                            elementCount: operation.InlineScalar,
                            viewWords: operation.WordCount,
                            writeWords: out var _))
                    {
                        throw new InvalidOperationException(
                            message: "Indirect buffer store batch geometry exceeds its proved view.");
                    }
                }

                for (var index = 0; index < packets.Length; index += 3)
                {
                    ExecuteNativeBufferStorePacket(
                        queue: queue,
                        operation: operation,
                        packet: packets.AsSpan(
                            start: index,
                            length: 3));
                }
            }

            return;
        }

        ExecuteNativeBufferStorePacket(
            queue: queue,
            operation: operation,
            packet: default(ReadOnlySpan<uint>));
    }

    private static void ExecuteNativeBufferStorePacket(
        nint queue,
        NativeBufferStoreBoundary operation,
        ReadOnlySpan<uint> packet)
    {
        lock (HostResourceGate)
        {
            if (queue == 0)
            {
                throw new InvalidOperationException(message: "Native buffer store requires a live queue.");
            }

            // Preserve the exact original authority extent separately from the
            // actual write extent. A zero packet never touches a destination view.
            var proofWords = operation.WordCount;

            if (operation.Indirect is { } source)
            {
                Span<uint> dimensions = stackalloc uint[IndirectDispatchSource.Bytes / sizeof(uint)];

                if (!packet.IsEmpty)
                {
                    packet.CopyTo(destination: dimensions);
                }
                else if (!TryReadIndirectDispatchPacket(
                             source: source,
                             dimensions: dimensions,
                             reason: out var reason))
                {
                    throw new InvalidOperationException(message: $"Indirect buffer store packet refused: {reason}.");
                }

                if (dimensions.Contains(value: 0U))
                {
                    Interlocked.Increment(location: ref _dispatches);

                    return;
                }

                var plan = operation.Plan;

                if (!plan.TryGetWriteWords(
                        groupsX: dimensions[index: 0],
                        groupsY: dimensions[index: 1],
                        groupsZ: dimensions[index: 2],
                        elementCount: operation.InlineScalar,
                        viewWords: proofWords,
                        writeWords: out var words))
                {
                    throw new InvalidOperationException(
                        message: "Indirect buffer store geometry exceeds its proved view.");
                }

                if (words == 0)
                {
                    Interlocked.Increment(location: ref _dispatches);

                    return;
                }

                operation = operation with
                {
                    WordCount = words,
                    GroupsX = dimensions[0],
                    StoreCount = plan.Strided
                        ? dimensions[index: 0] * plan.StoreGroupWidth
                        : 0
                };
            }

            var gpuResult = TryExecuteGuestStoreGpu(queue, operation);

            if (!TryResolveNativeBufferStoreTarget(
                    handle: operation.Target.Handle,
                    plan: operation.Plan,
                    view: out var view)
                || view != operation.Target
                || !TrySnapshotBufferStoreBacking(
                    view: view,
                    words: proofWords,
                    kind: out var backingKind,
                    backing: out var backing)
                || backingKind != operation.BackingKind
                || !backing
                    .AsSpan()
                    .SequenceEqual(other: operation.Backing.AsSpan()))
            {
                throw new InvalidOperationException(
                    message: "Native buffer store backing or view changed before publication.");
            }

            var mappedPublished = false;

            if (view.Resource != 0 && backingKind == MappedTransferBacking && CanUseBatchBufferPublication())
            {
                lock (GpuWritableBackingGate)
                {
                    var size = (ulong)proofWords * sizeof(uint);

                    if (!_gpuWritableBackingHistoryIncomplete
                        && !HasGpuWritableBackingOverlap(
                            address: view.Address,
                            bytes: size))
                    {
                        mappedPublished = TryUseMappedBufferAuthority(
                            address: view.Address,
                            bytes: size,
                            runs: backing,
                            publish: () => PublishNativeBufferStore(
                                view: view,
                                operation: operation,
                                mappedLease: true,
                                gpuResult: gpuResult));
                    }
                }
            }

            if (mappedPublished)
            {
                // Publication completed inside the checked mapping lease.
            }
            else if (view.Resource == 0)
            {
                // Lock order: HostResourceGate -> GpuWritableBackingGate -> HLE ViewGate.
                // Guest synchronization remains mandatory for concurrent CPU stores.
                lock (GpuWritableBackingGate)
                {
                    var size = (ulong)proofWords * sizeof(uint);

                    if (_gpuWritableBackingHistoryIncomplete
                        || HasGpuWritableBackingOverlap(
                            address: view.Address,
                            bytes: size))
                    {
                        throw new InvalidOperationException(
                            message: "Placed buffer store overlaps GPU-writable backing history.");
                    }

                    if (backingKind == MappedTransferBacking)
                    {
                        // Recheck physical identity and hold the mapping lease through all writes.
                        if (!TryUseMappedBufferAuthority(
                                address: view.Address,
                                bytes: size,
                                runs: backing,
                                publish: () => PublishNativeBufferStore(
                                    view: view,
                                    operation: operation,
                                    mappedLease: true,
                                    gpuResult: gpuResult)))
                        {
                            throw new InvalidOperationException(
                                message: "Placed buffer store physical authority changed.");
                        }
                    }
                    else
                    {
                        PublishNativeBufferStore(
                            view: view,
                            operation: operation,
                            gpuResult: gpuResult);
                    }
                }
            }
            else
            {
                PublishNativeBufferStore(
                    view: view,
                    operation: operation,
                    gpuResult: gpuResult);
            }
        }

        Interlocked.Increment(location: ref _dispatches);

        TraceGraphicsSuccess(
            message: $"[graphics] IRX-BUFFER-STORE COMPLETED: typed={operation.Plan.Typed}; "
            + $"indexed={operation.Plan.Indexed}; words={operation.WordCount}.");
    }

    private static void PublishNativeBufferStore(
        in CpuBufferView view,
        NativeBufferStoreBoundary operation,
        bool mappedLease = false,
        GuestStoreReadback? gpuResult = null)
    {
        if (gpuResult is not null)
        {
            PublishGuestStoreGpu(view, gpuResult);
            return;
        }

        var plan = operation.Plan;
        ReadOnlySpan<uint> words = [plan.First, plan.Second, plan.Third, plan.Fourth];

        if (!plan.RecordStores.IsDefault)
        {
            PublishStructuredRecordStores(view, operation, mappedLease);
            return;
        }

        if (!plan.ScalarStores.IsDefault)
        {
            Span<uint> scratch = stackalloc uint[4];

            foreach (var store in plan.ScalarStores)
            {
                store.CopyWords(destination: scratch);

                WriteGuestBufferWords(
                    address: view.Address + store.Offset,
                    words: scratch[..store.Width]);
            }

            return;
        }

        if (plan.RelocatedScalarTable)
        {
            foreach (var offset in plan.ScalarStoreOffsets)
            {
                WriteGuestBufferWords(
                    address: view.Address + offset,
                    words: words[..plan.WordsPerStore]);
            }

            return;
        }

        if (!plan.Strided)
        {
            if (plan.Indexed)
            {
                if (!TryPublishBufferPattern(
                        view: view with { Bytes = checked(operation.WordCount * sizeof(uint)) },
                        pattern: [0U],
                        count: (uint)operation.WordCount,
                        strideWords: 1,
                        mappedLease: mappedLease))
                {
                    PublishNativeBufferZeroes(
                        address: view.Address,
                        wordCount: operation.WordCount);
                }
            }
            else
            {
                // WordCount covers the proved prefix extent, including an untouched offset.
                // Only the actual store words are published; no padding or intervening bytes change.
                WriteGuestBufferWords(
                    address: view.Address + plan.ByteOffset,
                    words: words[..plan.WordsPerStore]);
            }

            return;
        }

        var pattern = words[..plan.WordsPerStore];
        var stride = operation.StrideWords;

        if (TryPublishBufferPattern(
                view: view with { Bytes = checked(operation.WordCount * sizeof(uint)) },
                pattern: pattern,
                count: operation.StoreCount,
                strideWords: stride,
                mappedLease: mappedLease))
        {
            return;
        }

        if (stride == (uint)pattern.Length)
        {
            // Contiguous stores share bounded stack scratch and one guarded write per chunk.
            // Sparse stores must preserve the intervening bytes instead of reading and overwriting them.
            Span<uint> block = stackalloc uint[BufferStorePatternWords];
            var recordsPerBlock = block.Length / pattern.Length;
            var chunkWords = recordsPerBlock * pattern.Length;

            for (var index = 0; index < chunkWords; index += pattern.Length)
            {
                pattern.CopyTo(destination: block[index..]);
            }

            var remaining = operation.WordCount;
            var address = view.Address;

            while (remaining != 0)
            {
                var count = Math.Min(
                    val1: remaining,
                    val2: chunkWords);

                WriteGuestBufferWords(
                    address: address,
                    words: block[..count]);

                address += (ulong)count * sizeof(uint);
                remaining -= count;
            }

            return;
        }

        // The validated dispatch extent proves non-overlap and prevents 32-bit guest offset wrap.
        for (var record = 0U; record < operation.StoreCount; record++)
        {
            WriteGuestBufferWords(
                address: view.Address + (ulong)record * stride * sizeof(uint),
                words: pattern);
        }
    }

    private static void PublishNativeBufferZeroes(
        ulong address,
        int wordCount)
    {
        // Each output byte is written once. The shared zero block bounds scratch and avoids an allocation per dispatch.
        while (wordCount != 0)
        {
            var count = Math.Min(
                val1: wordCount,
                val2: BufferStoreZeroes.Length);

            WriteGuestBufferWords(
                address: address,
                words: BufferStoreZeroes.AsSpan(
                    start: 0,
                    length: count));

            address += (ulong)count * sizeof(uint);
            wordCount -= count;
        }
    }

    private static void PublishStructuredRecordStores(in CpuBufferView view,
        NativeBufferStoreBoundary operation, bool mappedLease)
    {
        var plan = operation.Plan;
        var records = plan.Indexed ? operation.StoreCount : 1U;
        var strideWords = plan.Output.ShapeOrStride / sizeof(uint);
        Span<uint> scratch = stackalloc uint[4];
        // Every field is disjoint across records. Use the existing guarded bulk
        // writer once per field rather than once per record whenever authority permits.
        foreach (var store in plan.RecordStores)
        {
            store.CopyWords(scratch);
            var target = view with
            {
                Address = checked(view.Address + store.Offset),
                Bytes = checked(operation.WordCount * sizeof(uint) - (int)store.Offset)
            };
            if (TryPublishBufferPattern(target, scratch[..store.Width], records, strideWords, mappedLease))
            {
                continue;
            }
            for (var record = 0U; record < records; record++)
            {
                WriteGuestBufferWords(target.Address + (ulong)record * plan.Output.ShapeOrStride,
                    scratch[..store.Width]);
            }
        }
    }

}
