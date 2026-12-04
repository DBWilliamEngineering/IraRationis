/*
 * @file NativeBufferStoreExecution.cs
 * @description Resolves typed and raw buffer initialization and publishes its exact writes in guest queue order.
 * @author Damon William
 * @date 2026-12-04
 */

using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Compute.Models;
using TerraFX.Interop.DirectX;
using MappedBackingRun = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const string ScalarBufferStoreRoot = "6D7FD31D026631AB5C796B657D85159D02FA2ECB33A912BA8B2C1C88A1AD6159";
    private const string IndexedBufferStoreRoot = "16A3165714A35EEA5D1771E8F422D254FE331DD9B8A262FAF6D70C5B1134849D";
    private const int ScalarBufferStoreRootBytes = 1304;
    private const int IndexedBufferStoreRootBytes = 1280;
    private const string OwnedBufferStoreBacking = "owned";
    private const int ZeroFillChunkBytes = 64 * 1024;
    private static readonly uint[] BufferStoreZeroes = new uint[ZeroFillChunkBytes / sizeof(uint)];
    private static readonly ConditionalWeakTable<ComputePipelineState, StrongBox<NativeBufferStorePlan?>> BufferStorePlans = new();

    private static NativeBufferStorePlan? PrepareNativeBufferStore(ComputePipelineState pipeline)
    {
        if (!IsRootSignature(pipeline.Root) || pipeline.Shader.Bytes.Length > NativeBufferStoreCompiler.MaximumContainerBytes)
        {
            return null;
        }

        var root = RootSignatureBlob(pipeline.Root);

        if (root.Length is not (ScalarBufferStoreRootBytes or IndexedBufferStoreRootBytes))
        {
            return null;
        }

        var rootHash = Convert.ToHexString(SHA256.HashData(root));

        if (rootHash is not (ScalarBufferStoreRoot or IndexedBufferStoreRoot))
        {
            return null;
        }

        var decoded = NativeBufferStoreCompiler.Translate(pipeline.Shader.Bytes);
        return decoded is { } plan && MatchesBufferStoreRoot(plan, rootHash) ? plan : null;
    }

    private static bool MatchesBufferStoreRoot(NativeBufferStorePlan plan, string rootHash)
    {
        // The serialized register numbers and console-native resource ordinals have different meanings.
        return rootHash == (plan.Indexed ? IndexedBufferStoreRoot : ScalarBufferStoreRoot);
    }

    private static bool TryRecordNativeBufferStore(nint list, RecordedCommandState state, ComputePipelineState pipeline,
        uint groupsX, uint groupsY, uint groupsZ, uint flags)
    {
        var preparation = BufferStorePlans.GetValue(pipeline,
            static metadata => new StrongBox<NativeBufferStorePlan?>(PrepareNativeBufferStore(metadata)));

        if (preparation.Value is not { } plan)
        {
            return false;
        }

        if (_host == null || Host(list) == 0 || *(uint*)(list + 0x10) != 0 || flags != 0 ||
            state.Compute.Signature != pipeline.Root || state.Compute.Views.Count != 0 ||
            state.Compute.Tables.Count != 1 || state.MemoryBoundaries.Count >= MaximumMemoryOperations ||
            !state.Compute.Tables.TryGetValue(plan.Output.Slot, out var table) ||
            !TryReadBufferStoreCount(state.Compute, plan.Indexed, out var count))
        {
            return RejectColorLutDispatch("native buffer store dispatch, root table or inline count");
        }

        if (!TryBufferInitializationHandle(table, plan.Output, out var handle) ||
            !TryResolveNativeBufferStoreTarget(handle, plan, out var view) ||
            !plan.TryGetWriteWords(groupsX, groupsY, groupsZ, count, view.Bytes / sizeof(uint), out var words))
        {
            return RejectColorLutDispatch("native buffer store UAV, element range or dispatch geometry");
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

        state.RetainObject(view.Resource);
        var operation = new NativeBufferStoreBoundary(view, plan, words, backingKind, backing);
        SealMemoryBoundary(list, state, null, null, new DeferredCopy(0, 0, 0, BufferStore: operation));
        TraceGraphicsSuccess($"[graphics] IRX-BUFFER-STORE RECORDED: shader={pipeline.Hash}; typed={plan.Typed}; " +
                             $"indexed={plan.Indexed}; count={count}; words={words}; backing={backingKind}.");
        return true;
    }

    private static bool TryReadBufferStoreCount(RecordedRootState state, bool indexed, out uint count)
    {
        count = 0;

        if (!indexed)
        {
            return state.Constants.Count == 0;
        }

        if (state.Constants.Count != 1 ||
            !state.Constants.TryGetValue(NativeBufferStorePlan.CountRootSlot, out var words) || words.Length == 0)
        {
            return false;
        }

        count = words[0];
        return true;
    }

    private static bool TryResolveNativeBufferStoreTarget(ulong handle, NativeBufferStorePlan plan, out CpuBufferView view)
    {
        var typedFormat = plan.Typed ? DXGI_FORMAT.DXGI_FORMAT_R32_UINT : (DXGI_FORMAT?)null;
        return TryResolveCpuBufferView(handle, 0, ObservedCpuUavAdditionalFlag, out view, typedFormat);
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

        if (HasOwnedTextureBacking((ResourceObject*)view.Resource))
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

            if (operation.Plan.Indexed)
            {
                PublishNativeBufferZeroes(view.Address, operation.WordCount);
            }
            else
            {
                var plan = operation.Plan;
                ReadOnlySpan<uint> words = [plan.First, plan.Second, plan.Third, plan.Fourth];
                WriteGuestBufferWords(view.Address, words[..operation.WordCount]);
            }
        }

        Interlocked.Increment(ref _dispatches);
        TraceGraphicsSuccess($"[graphics] IRX-BUFFER-STORE COMPLETED: typed={operation.Plan.Typed}; " +
                             $"indexed={operation.Plan.Indexed}; words={operation.WordCount}.");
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
