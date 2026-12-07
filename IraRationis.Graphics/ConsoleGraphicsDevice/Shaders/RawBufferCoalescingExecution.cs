// /*
//  * @file RawBufferCoalescingExecution.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\RawBufferCoalescingExecution.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file RawBufferCoalescingExecution.cs
 * @description Binds the native raw-buffer coalescer and publishes its ordered writes into guest memory.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Diagnostics.Models;
using IraRationis.Graphics.Resources;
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

    private static readonly ConditionalWeakTable<ComputeShaderContainer, RawCoalescingClassification>
        RawCoalescingPlans = new();

    private static RawCoalescingClassification ClassifyRawCoalescing(
        ComputeShaderContainer shader)
    {
        try
        {
            var programs = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: shader.Bytes));

            if (programs is [var program]
                && RawBufferCoalescingCompiler.TryReadBindings(
                    program: program,
                    heapOffset: out var records,
                    binsOffset: out var bins,
                    constantOffset: out var constants))
            {
                return new RawCoalescingClassification(
                    Valid: true,
                    Records: records,
                    Bins: bins,
                    Constants: constants);
            }
        }
        catch (Exception exception) when (exception is InvalidDataException
                                              or IOException
                                              or ArgumentException
                                              or OverflowException
                                              or NotSupportedException)
        {
            // Immutable malformed shader identity: cache a refusal, not an executable program.
        }

        return new RawCoalescingClassification(
            Valid: false,
            Records: 0,
            Bins: 0,
            Constants: 0);
    }

    private static bool TryRecordRawBufferCoalescing(
        nint list,
        RecordedCommandState state,
        ComputePipelineState pipeline,
        uint groupsX,
        uint groupsY,
        uint groupsZ,
        uint flags)
    {
        if (_host == null
            || Host(value: list) == 0
            || !IsBufferStoreCommandList(listType: *(uint*)(list + 0x10))
            || flags != 0
            || groupsX != 1
            || groupsY != 1
            || groupsZ != 1
            || state.Compute.Signature != pipeline.Root
            || !IsRootSignature(value: pipeline.Root)
            || state.Compute.Constants.Count != 0
            || state.Compute.Views.Count != 0
            || state.MemoryBoundaries.Count >= MaximumMemoryOperations
            || !state.Compute.Tables.TryGetValue(
                key: RawBufferCoalescingCompiler.TableSlot,
                value: out var table)
            || Convert.ToHexString(inArray: SHA256.HashData(source: RootSignatureBlob(value: pipeline.Root)))
            != RawBufferCoalescingCompiler.RootHash)
        {
            return RejectColorLutDispatch(reason: "raw coalescing dispatch or root layout");
        }

        var plan = RawCoalescingPlans.GetValue(
            key: pipeline.Shader,
            createValueCallback: ClassifyRawCoalescing);

        if (!plan.Valid
            || !TryRawCoalescingHandle(
                table: table,
                offset: plan.Records,
                handle: out var recordHandle)
            || !TryRawCoalescingHandle(
                table: table,
                offset: plan.Bins,
                handle: out var binHandle)
            || !TryRawCoalescingHandle(
                table: table,
                offset: plan.Constants,
                handle: out var constantHandle)
            || !TryResolveRawCoalescingView(
                handle: recordHandle,
                view: out var records)
            || !TryResolveRawCoalescingView(
                handle: binHandle,
                view: out var bins)
            || !TryReadConstantDescriptor(
                address: constantHandle,
                minimum: RawBufferCoalescingParameters.ConstantBytes,
                descriptor: out var constants)
            || constants.Size != RawBufferCoalescingParameters.ConstantBytes
            || !TryProveRawCoalescingBacking(
                records: records,
                bins: bins,
                proof: out var backing))
        {
            return RejectColorLutDispatch(reason: "raw coalescing UAV/CBV binding or disjoint backing");
        }

        state.RetainObject(value: records.Resource);
        state.RetainObject(value: bins.Resource);

        var operation = new RawBufferCoalescingBoundary(
            Records: records,
            Bins: bins,
            ConstantHandle: constantHandle,
            Backing: backing);

        SealMemoryBoundary(
            self: list,
            state: state,
            write: null,
            wait: null,
            copy: new DeferredCopy(
                Destination: 0,
                Source: 0,
                Size: 0,
                RawBufferCoalescing: operation));

        TraceGraphicsSuccess(
            message: $"[graphics] IRX-RAW-COALESCE RECORDED: heapBytes={records.Bytes}; binBytes={bins.Bytes}.");

        return true;
    }

    private static bool TryRawCoalescingHandle(
        ulong table,
        ulong offset,
        out ulong handle)
    {
        handle = 0;

        if (table == 0
            || table > (ulong)nint.MaxValue - RawCoalescingViewBytes
            || offset > (ulong)nint.MaxValue - RawCoalescingViewBytes - table)
        {
            return false;
        }

        handle = table + offset;

        return true;
    }

    private static bool TryResolveRawCoalescingView(
        ulong handle,
        out CpuBufferView view)
    {
        return TryResolveCpuBufferView(
            handle: handle,
            structureStride: 0,
            allowedAdditionalFlags: 0,
            view: out view);
    }

    private static bool TryResolveCpuBufferView(
        ulong handle,
        uint structureStride,
        uint allowedAdditionalFlags,
        out CpuBufferView view,
        DXGI_FORMAT? typedFormat = null,
        uint firstRecordBytes = 0)
    {
        view = default(CpuBufferView);

        if (!TryReadMappingRecord(
                address: handle,
                result: out DescriptorToken token)
            || token.Tag != DescriptorTag
            || token.Kind != RawCoalescingUavToken)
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
                Kind: RawCoalescingUavToken, Counter: 0,
                Description: { Length: RawCoalescingViewBytes } bytes
            }
            || !IsResource(value: metadata.Resource))
        {
            return false;
        }

        var description = MemoryMarshal.Read<D3D12_UNORDERED_ACCESS_VIEW_DESC>(source: bytes);
        var resource = (ResourceObject*)metadata.Resource;

        if (resource->Generation != metadata.ResourceGeneration
            || resource->HostResource != 0
            || resource->HostWriterQueue != 0
            || !CpuBufferUavLayout.TryNormalize(
                view: description,
                resource: resource->Description,
                address: resource->Address,
                structureStride: structureStride,
                typedFormat: typedFormat,
                allowedAdditionalFlags: allowedAdditionalFlags,
                firstRecordBytes: firstRecordBytes,
                start: out var start,
                bytes: out var length))
        {
            return false;
        }

        view = new CpuBufferView(
            Handle: handle,
            Token: token.Id,
            Resource: metadata.Resource,
            Generation: metadata.ResourceGeneration,
            Address: start,
            Bytes: length);

        return true;
    }

    private static bool TryProveRawCoalescingBacking(
        in CpuBufferView records,
        in CpuBufferView bins,
        out RawCoalescingBackingProof? proof)
    {
        proof = null;

        if (records.Resource == bins.Resource
            || (records.Address < bins.Address + (uint)bins.Bytes
                && bins.Address < records.Address + (uint)records.Bytes)
            || !DescriptorRange(
                address: records.Address,
                size: (uint)records.Bytes,
                writable: true)
            || !DescriptorRange(
                address: bins.Address,
                size: (uint)bins.Bytes,
                writable: true))
        {
            return false;
        }

        if (HasOwnedTextureBacking(resource: (ResourceObject*)records.Resource)
            && HasOwnedTextureBacking(resource: (ResourceObject*)bins.Resource))
        {
            return true;
        }

        var describe = _describeTextureMappedBackingPair;

        if (describe is null)
        {
            return false;
        }

        (var recordBacking, var binBacking) = describe(
            arg1: records.Address,
            arg2: (uint)records.Bytes,
            arg3: bins.Address,
            arg4: (uint)bins.Bytes);

        var recordMapped = recordBacking.Status == MappedTransferBacking
            && CoversBacking(
                runs: recordBacking.Runs,
                bytes: (uint)records.Bytes);

        var binMapped = binBacking.Status == MappedTransferBacking
            && CoversBacking(
                runs: binBacking.Runs,
                bytes: (uint)bins.Bytes);

        if ((!recordMapped && recordBacking.Status != PrivateTransferBacking)
            || (!binMapped && binBacking.Status != PrivateTransferBacking))
        {
            return false;
        }

        if (recordMapped
            && binMapped
            && CompareMappedBacking(
                current: recordBacking.Runs,
                previous: binBacking.Runs)
            != TextureBackingMatch.Different)
        {
            return false;
        }

        proof = new RawCoalescingBackingProof(
            RecordKind: recordBacking.Status,
            RecordRuns: recordBacking.Runs,
            BinKind: binBacking.Status,
            BinRuns: binBacking.Runs);

        return true;
    }

    private static bool IsRawCoalescingBackingCurrent(
        RawBufferCoalescingBoundary operation)
    {
        if (!TryProveRawCoalescingBacking(
                records: operation.Records,
                bins: operation.Bins,
                proof: out var current))
        {
            return false;
        }

        return operation.Backing is { } expected
            ? current is not null && expected.Matches(other: current)
            : current is null;
    }

    private static bool IsRawCoalescingViewCurrent(
        in CpuBufferView retained)
    {
        return TryResolveRawCoalescingView(
                handle: retained.Handle,
                view: out var current)
            && retained == current;
    }

    private static void ExecuteRawBufferCoalescing(
        nint queue,
        RawBufferCoalescingBoundary operation)
    {
        var records = operation.Records;
        var bins = operation.Bins;
        Span<byte> constantBytes = stackalloc byte[RawBufferCoalescingParameters.ConstantBytes];

        if (queue == 0
            || !IsRawCoalescingViewCurrent(retained: records)
            || !IsRawCoalescingViewCurrent(retained: bins)
            || !IsRawCoalescingBackingCurrent(operation: operation)
            || !TryReadConstantDescriptor(
                address: operation.ConstantHandle,
                minimum: constantBytes.Length,
                descriptor: out var constants)
            || constants.Size != constantBytes.Length
            || !TryReadGuestMemory(
                address: constants.Address,
                destination: constantBytes)
            || !TryReadConstantDescriptor(
                address: operation.ConstantHandle,
                minimum: constantBytes.Length,
                descriptor: out var currentConstants)
            || !MatchesConstantDescriptor(
                leftDescriptor: constants,
                rightDescriptor: currentConstants)
            || !RawBufferCoalescingParameters.TryRead(
                constants: constantBytes,
                parameters: out var parameters)
            || parameters.BinCount > bins.Bytes / sizeof(uint))
        {
            throw new InvalidOperationException(
                message: "Raw coalescing bindings or live constants changed before submission.");
        }

        var wordCount = records.Bytes / sizeof(uint);
        var maskCount = (wordCount + 63) / 64;
        var staging = ArrayPool<uint>.Shared.Rent(minimumLength: wordCount * 2);
        ulong[]? masks = null;

        try
        {
            masks = ArrayPool<ulong>.Shared.Rent(minimumLength: maskCount);

            var recordWords = staging.AsSpan(
                start: 0,
                length: wordCount);

            var accesses = staging.AsSpan(
                start: wordCount,
                length: wordCount);

            var writes = masks.AsSpan(
                start: 0,
                length: maskCount);

            Span<uint> binWords = stackalloc uint[parameters.BinCount];

            if (!TryReadGuestMemory(
                    address: records.Address,
                    destination: MemoryMarshal.AsBytes(span: recordWords))
                || !TryReadGuestMemory(
                    address: bins.Address,
                    destination: MemoryMarshal.AsBytes(span: binWords)))
            {
                throw new InvalidOperationException(message: "Raw coalescing CPU backing is unavailable.");
            }

            if (!RawBufferCoalescer.TryApply(
                    parameters: parameters,
                    records: recordWords,
                    bins: binWords,
                    accesses: accesses,
                    writes: writes,
                    reason: out var reason))
            {
                if (TrySkipUnsubmittedGraphicsWork(
                        operation: "RawBufferCoalescing",
                        reason: reason))
                {
                    return;
                }

                throw new InvalidOperationException(message: reason);
            }

            lock (HostResourceGate)
            {
                if (!IsRawCoalescingViewCurrent(retained: records)
                    || !IsRawCoalescingViewCurrent(retained: bins)
                    || !IsRawCoalescingBackingCurrent(operation: operation))
                {
                    throw new InvalidOperationException(
                        message: "Raw coalescing backing changed before write publication.");
                }

                PublishCoalescedRecordRanges(
                    view: records,
                    words: recordWords,
                    writes: writes);

                WriteGuestBufferWords(
                    address: bins.Address,
                    words: binWords);
            }
        }
        finally
        {
            if (masks is not null)
            {
                ArrayPool<ulong>.Shared.Return(array: masks);
            }

            ArrayPool<uint>.Shared.Return(array: staging);
        }

        Interlocked.Increment(location: ref _dispatches);

        TraceGraphicsSuccess(
            message: $"[graphics] IRX-RAW-COALESCE COMPLETED: bins={parameters.BinCount}; "
            + $"heapBytes={records.Bytes}; CPU-backed ordered stores.");
    }

    private static void PublishCoalescedRecordRanges(
        in CpuBufferView view,
        ReadOnlySpan<uint> words,
        ReadOnlySpan<ulong> writes)
    {
        if (TryPublishOwnedBufferMask(
                view: view,
                words: words,
                masks: writes))
        {
            return;
        }

        var address = view.Address;
        var start = 0;
        var end = 0;

        for (var word = 0; word < writes.Length; word++)
        {
            var mask = writes[index: word];

            while (mask != 0)
            {
                var index = word * 64 + BitOperations.TrailingZeroCount(value: mask);
                mask &= mask - 1;

                if (index != end)
                {
                    if (end > start)
                    {
                        WriteGuestBufferWords(
                            address: address + (ulong)start * sizeof(uint),
                            words: words[start..end]);
                    }

                    start = index;
                }

                end = index + 1;
            }
        }

        if (end > start)
        {
            WriteGuestBufferWords(
                address: address + (ulong)start * sizeof(uint),
                words: words[start..end]);
        }
    }

    private static void WriteGuestBufferWords(
        ulong address,
        ReadOnlySpan<uint> words)
    {
        var bytes = MemoryMarshal.AsBytes(span: words);

        fixed (byte* source = bytes)
        {
            nuint written = 0;
            _ = Interlocked.Increment(location: ref _bufferPublicationLegacyCalls);

            if (WriteProcessMemory(
                    process: -1,
                    address: (void*)(nuint)address,
                    buffer: source,
                    size: (nuint)bytes.Length,
                    transferred: &written)
                == 0
                || written != (nuint)bytes.Length)
            {
                throw new InvalidOperationException(message: "Raw coalescing guest write failed.");
            }
        }
    }

    private sealed record RawCoalescingClassification(
        bool Valid,
        ulong Records,
        ulong Bins,
        ulong Constants);
}
