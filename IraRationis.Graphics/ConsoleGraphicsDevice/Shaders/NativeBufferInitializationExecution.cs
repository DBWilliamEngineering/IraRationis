// /*
//  * @file NativeBufferInitializationExecution.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\NativeBufferInitializationExecution.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static readonly bool EnableNativeBufferInitialization =
        Environment.GetEnvironmentVariable(variable: "IRX_ENABLE_NATIVE_BUFFER_INITIALIZATION") == "1";
    private static readonly byte[] NativeBufferInitializationRoot =
        Convert.FromHexString(s: "5190CBB4EE92C5F4C341E9C649298B05750BF010239B35A260B947EE878D7F11");
    private static readonly ConditionalWeakTable<ComputeShaderContainer, BufferInitializationClassification>
        NativeBufferInitializationPlans = new();

    private static bool TryRecordNativeBufferInitialization(
        nint self,
        RecordedCommandState state,
        ComputePipelineState metadata,
        uint x,
        uint y,
        uint z,
        uint flags)
    {
        if (!EnableNativeBufferInitialization)
        {
            return false;
        }

        var classification = NativeBufferInitializationPlans.GetValue(
            key: metadata.Shader,
            createValueCallback: static shader =>
                new BufferInitializationClassification(
                    Plan: NativeBufferInitializationCompiler.Translate(container: shader.Bytes)));

        if (classification.Plan is not { } plan)
        {
            return false;
        }

        if (_host == null
            || Host(value: self) == 0
            || !IsBufferStoreCommandList(listType: *(uint*)(self + 0x10))
            || flags != 0
            || !plan.TryGetByteCount(
                groupsX: x,
                groupsY: y,
                groupsZ: z,
                bytes: out var bytes)
            || state.Compute.Signature != metadata.Root
            || !IsRootSignature(value: metadata.Root)
            || state.Compute.Tables.Count != 1
            || state.Compute.Constants.Count != 0
            || state.Compute.Views.Count != 0
            || state.MemoryBoundaries.Count >= MaximumMemoryOperations)
        {
            return RejectColorLutDispatch(reason: "buffer initialization dispatch or root contract differs");
        }

        // The native table offsets are not desktop descriptor indices. Until the full console root
        // ABI is decoded, allow only the independently captured serialized root layout.
        Span<byte> digest = stackalloc byte[32];

        SHA256.HashData(
            source: RootSignatureBlob(value: metadata.Root),
            destination: digest);

        if (!digest.SequenceEqual(other: NativeBufferInitializationRoot)
            || !state.Compute.Tables.TryGetValue(
                key: plan.Structured.Slot,
                value: out var table)
            || !TryBufferInitializationHandle(
                table: table,
                binding: plan.Structured,
                handle: out var structuredHandle)
            || !TryBufferInitializationHandle(
                table: table,
                binding: plan.Scalar,
                handle: out var scalarHandle)
            || !TryResolveNativeBufferInitializationTarget(
                handle: structuredHandle,
                bytes: bytes,
                structured: true,
                target: out var structured)
            || !TryResolveNativeBufferInitializationTarget(
                handle: scalarHandle,
                bytes: sizeof(uint),
                structured: false,
                target: out var scalar)
            || !NativeBufferInitializationDisjoint(
                a: structured,
                b: scalar))
        {
            return RejectColorLutDispatch(
                reason: "buffer initialization root, UAV extent, backing, or alias contract differs");
        }

        state.RetainObject(value: structured.Resource);
        state.RetainObject(value: scalar.Resource);

        var boundary = new NativeBufferInitializationBoundary(
            Plan: plan,
            Structured: structured,
            Scalar: scalar);

        SealMemoryBoundary(
            self: self,
            state: state,
            write: null,
            wait: null,
            copy: new DeferredCopy(
                Destination: 0,
                Source: 0,
                Size: 0,
                BufferInitialization: boundary));

        TraceGraphicsSuccess(
            message:
            $"[graphics] IRX-BUFFER-INIT RECORDED: groups={x}x{y}x{z}; bytes={bytes + 4}; CPU-backed ordered stores.");

        return true;
    }

    private static bool TryBufferInitializationHandle(
        ulong table,
        NativeResourceBinding binding,
        out ulong handle)
    {
        handle = 0;

        if (!binding.TryGetTableByteOffset(offset: out var offset)
            || table == 0
            || table > (ulong)nint.MaxValue
            || (ulong)nint.MaxValue - table < (ulong)sizeof(DescriptorToken)
            || offset > (ulong)nint.MaxValue - table - (ulong)sizeof(DescriptorToken))
        {
            return false;
        }

        handle = table + offset;

        return true;
    }

    private static bool TryResolveNativeBufferInitializationTarget(
        ulong handle,
        int bytes,
        bool structured,
        out NativeBufferInitializationTarget target)
    {
        target = default(NativeBufferInitializationTarget);

        if (!TryReadMappingRecord(
                address: handle,
                result: out DescriptorToken token)
            || token.Tag != DescriptorTag
            || token.Kind != 19)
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

        if (metadata is not { Kind: 19, Counter: 0, Extra: null }
            || metadata.Description is not { Length: 40 } view
            || !IsResource(value: metadata.Resource)
            || bytes <= 0
            || (bytes & 3) != 0
            || ReadDescriptorUInt32(
                bytes: view,
                offset: 0)
            != (structured
                ? 0U
                : 42U)
            || ReadDescriptorUInt32(
                bytes: view,
                offset: 4)
            != 1
            || BinaryPrimitives.ReadUInt64LittleEndian(source: view.AsSpan(start: 8)) != 0
            || ReadDescriptorUInt32(
                bytes: view,
                offset: 16)
            != (uint)(bytes
                / (structured
                    ? 8
                    : 4))
            || ReadDescriptorUInt32(
                bytes: view,
                offset: 20)
            != (structured
                ? 8U
                : 0U)
            || BinaryPrimitives.ReadUInt64LittleEndian(source: view.AsSpan(start: 24)) != 0
            || ReadDescriptorUInt32(
                bytes: view,
                offset: 32)
            != 0)
        {
            return false;
        }

        var resource = (ResourceObject*)metadata.Resource;

        target = new NativeBufferInitializationTarget(
            Handle: handle,
            DescriptorId: token.Id,
            Resource: metadata.Resource,
            Generation: metadata.ResourceGeneration,
            Address: resource->Address,
            Bytes: bytes);

        return NativeBufferInitializationStillBacked(target: target);
    }

    private static bool NativeBufferInitializationStillBacked(
        in NativeBufferInitializationTarget target)
    {
        if (!IsResource(value: target.Resource)
            || target.Address == 0
            || (target.Address & 3U) != 0
            || target.Bytes <= 0
            || target.Address > (ulong)nint.MaxValue - (uint)target.Bytes)
        {
            return false;
        }

        var resource = (ResourceObject*)target.Resource;
        var desc = resource->Description;

        return resource->Generation == target.Generation
            && resource->Address == target.Address
            && resource->HostResource == 0
            && resource->HostWriterQueue == 0
            && desc.Dimension == 1
            && desc.Format == 0
            && desc.Width == (ulong)target.Bytes
            && desc.Height == 1
            && desc.DepthOrArraySize == 1
            && desc.MipLevels == 1
            && desc.SampleCount == 1
            && desc.SampleQuality == 0
            && desc.Layout == 1
            && desc.Flags == 4;
    }

    private static bool NativeBufferInitializationDisjoint(
        in NativeBufferInitializationTarget a,
        in NativeBufferInitializationTarget b)
    {
        return a.Resource != b.Resource
            && (a.Address + (uint)a.Bytes <= b.Address || b.Address + (uint)b.Bytes <= a.Address);
    }

    private static void ExecuteNativeBufferInitialization(
        nint queue,
        NativeBufferInitializationBoundary boundary)
    {
        if (queue == 0
            || !TryResolveNativeBufferInitializationTarget(
                handle: boundary.Structured.Handle,
                bytes: boundary.Structured.Bytes,
                structured: true,
                target: out var structured)
            || !TryResolveNativeBufferInitializationTarget(
                handle: boundary.Scalar.Handle,
                bytes: sizeof(uint),
                structured: false,
                target: out var scalar)
            || structured != boundary.Structured
            || scalar != boundary.Scalar
            || !NativeBufferInitializationDisjoint(
                a: structured,
                b: scalar))
        {
            throw new InvalidOperationException(
                message: "Buffer initialization descriptors changed before ordered submission.");
        }

        // No host allocation may appear between revalidation and publication. Both buffers are complete
        // CPU-authoritative writes, never a host-to-guest synchronization or an inferred GPU writer.
        lock (HostResourceGate)
        {
            if (!NativeBufferInitializationStillBacked(target: structured)
                || !NativeBufferInitializationStillBacked(target: scalar))
            {
                throw new InvalidOperationException(
                    message: "Buffer initialization backing changed before publication.");
            }

            Span<byte> scratch = stackalloc byte[4096];
            Span<byte> scalarBytes = stackalloc byte[sizeof(uint)];

            // Preflight both ranges; a failed write still terminates rather than publishing a successful dispatch.
            if (!TryReadGuestMemory(
                    address: scalar.Address,
                    destination: scalarBytes))
            {
                throw new InvalidOperationException(message: "Buffer initialization scalar backing is unreadable.");
            }

            for (var offset = 0; offset < structured.Bytes; offset += scratch.Length)
            {
                var count = Math.Min(
                    val1: scratch.Length,
                    val2: structured.Bytes - offset);

                if (!TryReadGuestMemory(
                        address: structured.Address + (uint)offset,
                        destination: scratch[..count]))
                {
                    throw new InvalidOperationException(
                        message: "Buffer initialization structured backing is unreadable.");
                }
            }

            boundary.Plan.FillStructured(output: scratch);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: scalarBytes,
                value: boundary.Plan.ScalarWord);

            PublishNativeBufferInitializationBytes(
                address: scalar.Address,
                bytes: scalarBytes);

            for (var offset = 0; offset < structured.Bytes; offset += scratch.Length)
            {
                var count = Math.Min(
                    val1: scratch.Length,
                    val2: structured.Bytes - offset);

                PublishNativeBufferInitializationBytes(
                    address: structured.Address + (uint)offset,
                    bytes: scratch[..count]);
            }
        }

        Interlocked.Increment(location: ref _dispatches);

        TraceGraphicsSuccess(
            message:
            $"[graphics] IRX-BUFFER-INIT COMPLETED: {structured.Bytes + scalar.Bytes} guest-backed bytes; CPU stores; GPU dispatch=False.");
    }

    private static void PublishNativeBufferInitializationBytes(
        ulong address,
        ReadOnlySpan<byte> bytes)
    {
        fixed (byte* source = bytes)
        {
            nuint written = 0;

            if (WriteProcessMemory(
                    process: -1,
                    address: (void*)(nuint)address,
                    buffer: source,
                    size: (nuint)bytes.Length,
                    transferred: &written)
                == 0
                || written != (nuint)bytes.Length)
            {
                throw new InvalidOperationException(message: "Buffer initialization guest publication failed.");
            }
        }
    }

    private sealed record BufferInitializationClassification(
        NativeBufferInitializationPlan? Plan);
}
