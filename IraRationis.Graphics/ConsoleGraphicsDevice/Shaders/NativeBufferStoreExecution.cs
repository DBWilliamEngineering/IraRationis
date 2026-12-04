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

    private static NativeBufferStorePlan? PrepareNativeBufferStore(ComputePipelineState pipeline)
    {
        if (!IsRootSignature(pipeline.Root)
            || pipeline.Shader.Bytes.Length > NativeBufferStoreCompiler.MaximumContainerBytes)
        {
            return null;
        }

        var decoded = NativeBufferStoreCompiler.Translate(pipeline.Shader.Bytes);

        return decoded is { } plan && MatchesBufferStoreRoot(plan, RootSignatureBlob(pipeline.Root)) ? plan : null;
    }

    private static bool MatchesBufferStoreRoot(NativeBufferStorePlan plan, ReadOnlySpan<byte> root)
    {
        // RTS0 validates the argument slots. The native binding supplies the console table byte offset.
        return RootDescriptorResolver.HasSingleComputeUavTable(root, plan.Output.Slot,
            plan.Indexed ? NativeBufferStorePlan.CountRootSlot : null);
    }

    private static bool TryRecordNativeBufferStore(nint list, RecordedCommandState state, ComputePipelineState pipeline,
        uint groupsX, uint groupsY, uint groupsZ, uint flags, out bool recognized)
    {
        var preparation = BufferStorePlans.GetValue(pipeline,
            static metadata => new StrongBox<NativeBufferStorePlan?>(PrepareNativeBufferStore(metadata)));

        recognized = preparation.Value.HasValue;

        if (preparation.Value is not { } plan)
        {
            return false;
        }

        // Segment creation retains the allocator/list type. Guest root and pipeline state is
        // recorded in RecordedCommandState, not forwarded to the host command list.
        var listType = *(uint*)(list + 0x10);

        if (_host == null || Host(list) == 0 || !IsBufferStoreCommandList(listType) || flags != 0)
        {
            return RejectColorLutDispatch(
                $"native buffer store command list or flags; type={listType}; flags=0x{flags:X}");
        }

        if (state.Compute.Signature != pipeline.Root || state.Compute.Views.Count != 0 ||
            state.Compute.Tables.Count != 1 || state.MemoryBoundaries.Count >= MaximumMemoryOperations ||
            !state.Compute.Tables.TryGetValue(plan.Output.Slot, out var table))
        {
            return RejectColorLutDispatch("native buffer store root table or boundary budget");
        }

        if (!TryReadBufferStoreCount(state.Compute, plan.Indexed, out var count))
        {
            return RejectColorLutDispatch("native buffer store inline scalar missing or unwritten");
        }

        if (!TryBufferInitializationHandle(table, plan.Output, out var handle))
        {
            return RejectColorLutDispatch("native buffer store descriptor table address");
        }

        if (!TryResolveNativeBufferStoreTarget(handle, plan, out var view))
        {
            return RejectColorLutDispatch("native buffer store UAV format, extent, resource or placed view");
        }

        if (!plan.TryGetWriteWords(groupsX, groupsY, groupsZ, count, view.Bytes / sizeof(uint), out var words))
        {
            return RejectColorLutDispatch(
                $"native buffer store geometry or extent; groups={groupsX}x{groupsY}x{groupsZ}; " +
                $"scalar={count}; viewBytes={view.Bytes}; strided={plan.Strided}");
        }

        if (words == 0)
        {
            Interlocked.Increment(ref _dispatches);

            return true;
        }

        if (!TrySnapshotBufferStoreBacking(view, words, out var backingKind, out var backing))
        {
            return RejectColorLutDispatch("native buffer store requires writable CPU backing");
        }

        if (view.Resource != 0)
        {
            state.RetainObject(view.Resource);
        }

        var operation = new NativeBufferStoreBoundary(view, plan, words, backingKind, backing,
            plan.Strided ? groupsX * NativeBufferStorePlan.IndexedGroupWidth : 0,
            plan.Strided ? count / sizeof(uint) : 0);
        SealMemoryBoundary(list, state, null, null, new DeferredCopy(0, 0, 0, BufferStore: operation));
        TraceGraphicsSuccess($"[graphics] IRX-BUFFER-STORE RECORDED: shader={pipeline.Hash}; typed={plan.Typed}; " +
                             $"indexed={plan.Indexed}; strided={plan.Strided}; scalar={count}; words={words}; " +
                             $"placed={view.Resource == 0}; backing={backingKind}.");

        return true;
    }

    private static bool TryReadBufferStoreCount(RecordedRootState state, bool indexed, out uint count)
    {
        count = 0;

        if (!indexed)
        {
            return state.Constants.Count == 0;
        }

        return state.Constants.Count == 1 && state.TryGetFirstConstant(NativeBufferStorePlan.CountRootSlot, out count);
    }

    private static bool TryResolveNativeBufferStoreTarget(ulong handle, NativeBufferStorePlan plan,
        out CpuBufferView view)
    {
        var typedFormat = plan.Typed ? DXGI_FORMAT.DXGI_FORMAT_R32_UINT : (DXGI_FORMAT?)null;

        return TryResolveCpuBufferView(handle, 0, ObservedCpuUavAdditionalFlag, out view, typedFormat) ||
               TryResolvePlacedBufferStoreTarget(handle, plan.Typed, out view);
    }

    private static bool IsBufferStoreCommandList(uint listType)
    {
        return listType == (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT ||
               listType == (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_COMPUTE;
    }

    private static bool TryResolvePlacedBufferStoreTarget(ulong handle, bool typed, out CpuBufferView view)
    {
        view = default;

        if (!TryReadMappingRecord(handle, out DescriptorToken token) || token.Tag != DescriptorTag ||
            token.Kind != PlacedBufferStoreUavKind)
        {
            return false;
        }

        DescriptorMetadata? metadata;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(token.Id, out metadata);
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

        var uav = MemoryMarshal.Read<D3D12_UNORDERED_ACCESS_VIEW_DESC>(description);
        var buffer = uav.Anonymous.Buffer;
        var resource = MemoryMarshal.Read<ResourceDescription>(backing);
        var address = BinaryPrimitives.ReadUInt64LittleEndian(description.AsSpan(PlacedBufferStoreAddressOffset));
        var length = (ulong)buffer.NumElements * sizeof(uint);
        var expectedFormat = typed ? DXGI_FORMAT.DXGI_FORMAT_R32_UINT : DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS;
        var expectedFlags = typed
            ? D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_NONE
            : D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_RAW;
        const uint unorderedAccess = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;

        if (uav.Format != expectedFormat || uav.ViewDimension != D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_BUFFER ||
            buffer.Flags != expectedFlags || buffer.StructureByteStride != 0 || buffer.CounterOffsetInBytes != 0 ||
            length is 0 or > MaximumCpuBufferViewBytes ||
            resource.Dimension != (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_BUFFER ||
            resource.Format != (uint)DXGI_FORMAT.DXGI_FORMAT_UNKNOWN ||
            resource.Layout != (uint)D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_ROW_MAJOR ||
            resource.Height != 1 || resource.DepthOrArraySize != 1 || resource.MipLevels != 1 ||
            resource.SampleCount != 1 || resource.SampleQuality != 0 ||
            (resource.Flags != unorderedAccess && resource.Flags != (unorderedAccess | ObservedCpuUavAdditionalFlag)) ||
            length > resource.Width || buffer.FirstElement > (resource.Width - length) / sizeof(uint) ||
            address == 0 || (address & (sizeof(uint) - 1)) != 0 || address > (ulong)nint.MaxValue ||
            resource.Width > (ulong)nint.MaxValue - address)
        {
            return false;
        }

        var offset = buffer.FirstElement * sizeof(uint);
        view = new CpuBufferView(handle, token.Id, 0, 0, address + offset, (int)length);

        return true;
    }

    private static bool TrySnapshotBufferStoreBacking(in CpuBufferView view, int words, out string kind,
        out ImmutableArray<MappedBackingRun> backing)
    {
        kind = string.Empty;
        backing = default;
        var size = (ulong)words * sizeof(uint);

        if (!DescriptorRange(view.Address, size, true))
        {
            return false;
        }

        if (view.Resource != 0 && HasOwnedTextureBacking((ResourceObject*)view.Resource))
        {
            kind = OwnedBufferStoreBacking;

            return true;
        }

        if (_describeTextureMappedBackingPair is not { } describe)
        {
            return false;
        }

        var (source, _) = describe(view.Address, size, view.Address, size);

        if (source.Status != PrivateTransferBacking &&
            (source.Status != MappedTransferBacking || !CoversBacking(source.Runs, size)))
        {
            return false;
        }

        // Placed descriptors have no retained resource object. Require both virtual and
        // physical exclusion proofs for mapped stores; private backing retains its existing contract.
        if (view.Resource == 0)
        {
            lock (GpuWritableBackingGate)
            {
                var overlapsGpuHistory = HasGpuWritableBackingOverlap(view.Address, size);
                var physicalAllowed = source.Status == PrivateTransferBacking ||
                                      (!_gpuWritableBackingHistoryIncomplete && !overlapsGpuHistory &&
                                       TryUseMappedBufferAuthority(view.Address, size, source.Runs));

                if (_gpuWritableBackingHistoryIncomplete || overlapsGpuHistory || !physicalAllowed)
                {
                    Console.Error.WriteLine($"[graphics] Placed buffer store backing refused: status={source.Status}; " +
                                            $"address=0x{view.Address:X}; bytes={size}; " +
                                            $"historyIncomplete={_gpuWritableBackingHistoryIncomplete}; overlap={overlapsGpuHistory}; " +
                                            $"physicalAllowed={physicalAllowed}; physicalHistoryIncomplete={_mappedGpuReservationHistoryIncomplete}.");

                    return false;
                }
            }
        }

        kind = source.Status;
        backing = source.Runs;

        return true;
    }

    private static void ExecuteNativeBufferStore(nint queue, NativeBufferStoreBoundary operation)
    {
        lock (HostResourceGate)
        {
            if (queue == 0 ||
                !TryResolveNativeBufferStoreTarget(operation.Target.Handle, operation.Plan, out var view) ||
                view != operation.Target ||
                !TrySnapshotBufferStoreBacking(view, operation.WordCount, out var backingKind, out var backing) ||
                backingKind != operation.BackingKind || !backing.AsSpan().SequenceEqual(operation.Backing.AsSpan()))
            {
                throw new InvalidOperationException("Native buffer store backing or view changed before publication.");
            }

            if (view.Resource == 0)
            {
                // Lock order: HostResourceGate -> GpuWritableBackingGate -> HLE ViewGate.
                // Guest synchronization remains mandatory for concurrent CPU stores.
                lock (GpuWritableBackingGate)
                {
                    var size = (ulong)operation.WordCount * sizeof(uint);

                    if (_gpuWritableBackingHistoryIncomplete || HasGpuWritableBackingOverlap(view.Address, size))
                    {
                        throw new InvalidOperationException(
                            "Placed buffer store overlaps GPU-writable backing history.");
                    }

                    if (backingKind == MappedTransferBacking)
                    {
                        // Recheck physical identity and hold the mapping lease through all writes.
                        if (!TryUseMappedBufferAuthority(view.Address, size, backing,
                                () => PublishNativeBufferStore(view, operation)))
                        {
                            throw new InvalidOperationException("Placed buffer store physical authority changed.");
                        }
                    }
                    else
                    {
                        PublishNativeBufferStore(view, operation);
                    }
                }
            }
            else
            {
                PublishNativeBufferStore(view, operation);
            }
        }

        Interlocked.Increment(ref _dispatches);
        TraceGraphicsSuccess($"[graphics] IRX-BUFFER-STORE COMPLETED: typed={operation.Plan.Typed}; " +
                             $"indexed={operation.Plan.Indexed}; words={operation.WordCount}.");
    }

    private static void PublishNativeBufferStore(in CpuBufferView view, NativeBufferStoreBoundary operation)
    {
        var plan = operation.Plan;
        ReadOnlySpan<uint> words = [plan.First, plan.Second, plan.Third, plan.Fourth];

        if (!plan.Strided)
        {
            if (plan.Indexed)
            {
                PublishNativeBufferZeroes(view.Address, operation.WordCount);
            }
            else
            {
                WriteGuestBufferWords(view.Address, words[..operation.WordCount]);
            }

            return;
        }

        var pattern = words[..plan.WordsPerStore];
        var stride = operation.StrideWords;

        if (stride == (uint)pattern.Length)
        {
            // Contiguous stores share bounded stack scratch and one guarded write per chunk.
            // Sparse stores must preserve the intervening bytes instead of reading and overwriting them.
            Span<uint> block = stackalloc uint[BufferStorePatternWords];
            var recordsPerBlock = block.Length / pattern.Length;
            var chunkWords = recordsPerBlock * pattern.Length;

            for (var index = 0; index < chunkWords; index += pattern.Length)
            {
                pattern.CopyTo(block[index..]);
            }

            var remaining = operation.WordCount;
            var address = view.Address;

            while (remaining != 0)
            {
                var count = Math.Min(remaining, chunkWords);
                WriteGuestBufferWords(address, block[..count]);
                address += (ulong)count * sizeof(uint);
                remaining -= count;
            }

            return;
        }

        // The validated dispatch extent proves non-overlap and prevents 32-bit guest offset wrap.
        for (var record = 0U; record < operation.StoreCount; record++)
        {
            WriteGuestBufferWords(view.Address + (ulong)record * stride * sizeof(uint), pattern);
        }
    }

    private static void PublishNativeBufferZeroes(ulong address, int wordCount)
    {
        // Each output byte is written once. The shared zero block bounds scratch and avoids an allocation per dispatch.
        while (wordCount != 0)
        {
            var count = Math.Min(wordCount, BufferStoreZeroes.Length);

            WriteGuestBufferWords(address, BufferStoreZeroes.AsSpan(0, count));

            address += (ulong)count * sizeof(uint);
            wordCount -= count;
        }
    }
}
