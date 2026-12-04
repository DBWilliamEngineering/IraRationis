/*
 * @file RawBufferCoalescingExecution.cs
 * @description Binds the native raw-buffer coalescer and publishes its ordered writes into guest memory.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Diagnostics.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int RawCoalescingViewBytes = 40;
    private const uint RawCoalescingUavToken = 19;
    private const int MaximumCpuBufferViewBytes = 16 * 1024 * 1024;

    private static bool TryRecordRawBufferCoalescing(nint list, RecordedCommandState state,
        ComputePipelineState pipeline, uint groupsX, uint groupsY, uint groupsZ, uint flags)
    {
        if (_host == null || Host(list) == 0 || *(uint*)(list + 0x10) != 0 || flags != 0 ||
            groupsX != 1 || groupsY != 1 || groupsZ != 1 || state.Compute.Signature != pipeline.Root ||
            !IsRootSignature(pipeline.Root) || state.Compute.Constants.Count != 0 || state.Compute.Views.Count != 0 ||
            state.MemoryBoundaries.Count >= MaximumMemoryOperations ||
            !state.Compute.Tables.TryGetValue(RawBufferCoalescingCompiler.TableSlot, out var table) ||
            Convert.ToHexString(SHA256.HashData(RootSignatureBlob(pipeline.Root)))
            != RawBufferCoalescingCompiler.RootHash)
        {
            return RejectColorLutDispatch("raw coalescing dispatch or root layout");
        }

        var programs = NativeProgramReader.Read(ShaderContainer.Parse(pipeline.Shader.Bytes));

        if (programs is not [var program] ||
            !RawBufferCoalescingCompiler.TryReadBindings(program, out var recordOffset, out var binOffset,
                out var constantOffset) ||
            !TryRawCoalescingHandle(table, recordOffset, out var recordHandle) ||
            !TryRawCoalescingHandle(table, binOffset, out var binHandle) ||
            !TryRawCoalescingHandle(table, constantOffset, out var constantHandle) ||
            !TryResolveRawCoalescingView(recordHandle, out var records) ||
            !TryResolveRawCoalescingView(binHandle, out var bins) ||
            !TryReadConstantDescriptor(constantHandle, RawBufferCoalescingParameters.ConstantBytes, out var constants)
            ||
            constants.Size != RawBufferCoalescingParameters.ConstantBytes ||
            !TryProveRawCoalescingBacking(records, bins, out var backing))
        {
            return RejectColorLutDispatch("raw coalescing UAV/CBV binding or disjoint backing");
        }

        state.RetainObject(records.Resource);
        state.RetainObject(bins.Resource);
        var operation = new RawBufferCoalescingBoundary(records, bins, constantHandle, backing);
        SealMemoryBoundary(list, state, null, null, new DeferredCopy(0, 0, 0, RawBufferCoalescing: operation));
        TraceGraphicsSuccess(
            $"[graphics] IRX-RAW-COALESCE RECORDED: heapBytes={records.Bytes}; binBytes={bins.Bytes}.");

        return true;
    }

    private static bool TryRawCoalescingHandle(ulong table, ulong offset, out ulong handle)
    {
        handle = 0;

        if (table == 0 || table > (ulong)nint.MaxValue - RawCoalescingViewBytes ||
            offset > (ulong)nint.MaxValue - RawCoalescingViewBytes - table)
        {
            return false;
        }

        handle = table + offset;

        return true;
    }

    private static bool TryResolveRawCoalescingView(ulong handle, out CpuBufferView view)
    {
        return TryResolveCpuBufferView(handle, 0, 0, out view);
    }

    private static bool TryResolveCpuBufferView(ulong handle, uint structureStride, uint allowedAdditionalFlags,
        out CpuBufferView view, DXGI_FORMAT? typedFormat = null)
    {
        view = default;

        if (!TryReadMappingRecord(handle, out DescriptorToken token) || token.Tag != DescriptorTag ||
            token.Kind != RawCoalescingUavToken)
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
                Kind: RawCoalescingUavToken, Counter: 0,
                Description: { Length: RawCoalescingViewBytes } bytes
            } || !IsResource(metadata.Resource))
        {
            return false;
        }

        var description = MemoryMarshal.Read<D3D12_UNORDERED_ACCESS_VIEW_DESC>(bytes);
        var buffer = description.Anonymous.Buffer;
        var resource = (ResourceObject*)metadata.Resource;
        var resourceDescription = resource->Description;
        var raw = structureStride == 0 && !typedFormat.HasValue;
        var elementBytes = structureStride == 0 ? sizeof(uint) : structureStride;
        var length = (ulong)buffer.NumElements * elementBytes;
        var viewFormat = typedFormat ?? (raw ? DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS : DXGI_FORMAT.DXGI_FORMAT_UNKNOWN);
        var viewFlags = raw
            ? D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_RAW
            : D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_NONE;
        const uint UnorderedAccess = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;

        if (description.Format != viewFormat ||
            description.ViewDimension != D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_BUFFER ||
            buffer.Flags != viewFlags || buffer.StructureByteStride != structureStride ||
            buffer.CounterOffsetInBytes != 0 || length is 0 or > MaximumCpuBufferViewBytes ||
            resource->Generation != metadata.ResourceGeneration || resource->Address == 0 ||
            resource->HostResource != 0 || resource->HostWriterQueue != 0 ||
            resourceDescription.Dimension != (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_BUFFER ||
            resourceDescription.Format != (uint)DXGI_FORMAT.DXGI_FORMAT_UNKNOWN ||
            resourceDescription.Layout != (uint)D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_ROW_MAJOR ||
            (resourceDescription.Flags != UnorderedAccess &&
             resourceDescription.Flags != (UnorderedAccess | allowedAdditionalFlags)) ||
            length > resourceDescription.Width
            || buffer.FirstElement > (resourceDescription.Width - length) / elementBytes)
        {
            return false;
        }

        var offset = buffer.FirstElement * elementBytes;

        if (resource->Address > (ulong)nint.MaxValue - length ||
            offset > (ulong)nint.MaxValue - length - resource->Address ||
            (resource->Address & (sizeof(uint) - 1)) != 0)
        {
            return false;
        }

        view = new CpuBufferView(handle, token.Id, metadata.Resource, metadata.ResourceGeneration,
            resource->Address + offset, (int)length);

        return true;
    }

    private static bool TryProveRawCoalescingBacking(in CpuBufferView records,
        in CpuBufferView bins, out RawCoalescingBackingProof? proof)
    {
        proof = null;

        if (records.Resource == bins.Resource ||
            (records.Address < bins.Address + (uint)bins.Bytes && bins.Address < records.Address + (uint)records.Bytes)
            ||
            !DescriptorRange(records.Address, (uint)records.Bytes, true) ||
            !DescriptorRange(bins.Address, (uint)bins.Bytes, true))
        {
            return false;
        }

        if (HasOwnedTextureBacking((ResourceObject*)records.Resource) &&
            HasOwnedTextureBacking((ResourceObject*)bins.Resource))
        {
            return true;
        }

        var describe = _describeTextureMappedBackingPair;

        if (describe is null)
        {
            return false;
        }

        var (recordBacking, binBacking) = describe(records.Address, (uint)records.Bytes,
            bins.Address, (uint)bins.Bytes);
        var recordMapped = recordBacking.Status == MappedTransferBacking &&
                           CoversBacking(recordBacking.Runs, (uint)records.Bytes);
        var binMapped = binBacking.Status == MappedTransferBacking &&
                        CoversBacking(binBacking.Runs, (uint)bins.Bytes);

        if ((!recordMapped && recordBacking.Status != PrivateTransferBacking) ||
            (!binMapped && binBacking.Status != PrivateTransferBacking))
        {
            return false;
        }

        if (recordMapped && binMapped &&
            CompareMappedBacking(recordBacking.Runs, binBacking.Runs) != TextureBackingMatch.Different)
        {
            return false;
        }

        proof = new RawCoalescingBackingProof(recordBacking.Status, recordBacking.Runs, binBacking.Status,
            binBacking.Runs);

        return true;
    }

    private static bool IsRawCoalescingBackingCurrent(RawBufferCoalescingBoundary operation)
    {
        if (!TryProveRawCoalescingBacking(operation.Records, operation.Bins, out var current))
        {
            return false;
        }

        return operation.Backing is { } expected ? current is not null && expected.Matches(current) : current is null;
    }

    private static bool IsRawCoalescingViewCurrent(in CpuBufferView retained)
    {
        return TryResolveRawCoalescingView(retained.Handle, out var current) && retained == current;
    }

    private static void ExecuteRawBufferCoalescing(nint queue, RawBufferCoalescingBoundary operation)
    {
        var records = operation.Records;
        var bins = operation.Bins;
        Span<byte> constantBytes = stackalloc byte[RawBufferCoalescingParameters.ConstantBytes];

        if (queue == 0 || !IsRawCoalescingViewCurrent(records) || !IsRawCoalescingViewCurrent(bins) ||
            !IsRawCoalescingBackingCurrent(operation) ||
            !TryReadConstantDescriptor(operation.ConstantHandle, constantBytes.Length, out var constants) ||
            constants.Size != constantBytes.Length || !TryReadGuestMemory(constants.Address, constantBytes) ||
            !TryReadConstantDescriptor(operation.ConstantHandle, constantBytes.Length, out var currentConstants) ||
            !MatchesConstantDescriptor(constants, currentConstants) ||
            !RawBufferCoalescingParameters.TryRead(constantBytes, out var parameters) ||
            parameters.BinCount > bins.Bytes / sizeof(uint))
        {
            throw new InvalidOperationException("Raw coalescing bindings or live constants changed before submission.");
        }

        var wordCount = records.Bytes / sizeof(uint);
        var maskCount = (wordCount + 63) / 64;
        var staging = ArrayPool<uint>.Shared.Rent(wordCount * 2);
        ulong[]? masks = null;

        try
        {
            masks = ArrayPool<ulong>.Shared.Rent(maskCount);
            var recordWords = staging.AsSpan(0, wordCount);
            var accesses = staging.AsSpan(wordCount, wordCount);
            var writes = masks.AsSpan(0, maskCount);
            Span<uint> binWords = stackalloc uint[parameters.BinCount];

            if (!TryReadGuestMemory(records.Address, MemoryMarshal.AsBytes(recordWords)) ||
                !TryReadGuestMemory(bins.Address, MemoryMarshal.AsBytes(binWords)))
            {
                throw new InvalidOperationException("Raw coalescing CPU backing is unavailable.");
            }

            if (!RawBufferCoalescer.TryApply(parameters, recordWords, binWords, accesses, writes, out var reason))
            {
                throw new InvalidOperationException(reason);
            }

            lock (HostResourceGate)
            {
                if (!IsRawCoalescingViewCurrent(records) || !IsRawCoalescingViewCurrent(bins) ||
                    !IsRawCoalescingBackingCurrent(operation))
                {
                    throw new InvalidOperationException("Raw coalescing backing changed before write publication.");
                }

                PublishCoalescedRecordRanges(records.Address, recordWords, writes);
                WriteGuestBufferWords(bins.Address, binWords);
            }
        }
        finally
        {
            if (masks is not null)
            {
                ArrayPool<ulong>.Shared.Return(masks);
            }

            ArrayPool<uint>.Shared.Return(staging);
        }

        Interlocked.Increment(ref _dispatches);
        TraceGraphicsSuccess($"[graphics] IRX-RAW-COALESCE COMPLETED: bins={parameters.BinCount}; " +
                             $"heapBytes={records.Bytes}; CPU-backed ordered stores.");
    }

    private static void PublishCoalescedRecordRanges(ulong address, ReadOnlySpan<uint> words,
        ReadOnlySpan<ulong> writes)
    {
        var start = 0;
        var end = 0;

        for (var word = 0; word < writes.Length; word++)
        {
            var mask = writes[word];

            while (mask != 0)
            {
                var index = word * 64 + BitOperations.TrailingZeroCount(mask);
                mask &= mask - 1;

                if (index != end)
                {
                    if (end > start)
                    {
                        WriteGuestBufferWords(address + (ulong)start * sizeof(uint), words[start..end]);
                    }

                    start = index;
                }

                end = index + 1;
            }
        }

        if (end > start)
        {
            WriteGuestBufferWords(address + (ulong)start * sizeof(uint), words[start..end]);
        }
    }

    private static void WriteGuestBufferWords(ulong address, ReadOnlySpan<uint> words)
    {
        var bytes = MemoryMarshal.AsBytes(words);

        fixed (byte* source = bytes)
        {
            nuint written = 0;

            if (WriteProcessMemory(-1, (void*)(nuint)address, source, (nuint)bytes.Length, &written) == 0 ||
                written != (nuint)bytes.Length)
            {
                throw new InvalidOperationException("Raw coalescing guest write failed.");
            }
        }
    }
}
