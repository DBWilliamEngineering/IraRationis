// SPDX-License-Identifier: GPL-3.0-or-later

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
        Environment.GetEnvironmentVariable("IRX_ENABLE_NATIVE_BUFFER_INITIALIZATION") == "1";
    private static readonly byte[] NativeBufferInitializationRoot =
        Convert.FromHexString("5190CBB4EE92C5F4C341E9C649298B05750BF010239B35A260B947EE878D7F11");
    private static readonly ConditionalWeakTable<ComputeShaderContainer, BufferInitializationClassification>
        NativeBufferInitializationPlans = new();

    private static bool TryRecordNativeBufferInitialization(nint self, RecordedCommandState state,
        ComputePipelineState metadata, uint x, uint y, uint z, uint flags)
    {
        if (!EnableNativeBufferInitialization)
        {
            return false;
        }

        var classification = NativeBufferInitializationPlans.GetValue(metadata.Shader,
            static shader =>
                new BufferInitializationClassification(NativeBufferInitializationCompiler.Translate(shader.Bytes)));

        if (classification.Plan is not { } plan)
        {
            return false;
        }

        if (_host == null || Host(self) == 0 || !IsBufferStoreCommandList(*(uint*)(self + 0x10)) || flags != 0 ||
            !plan.TryGetByteCount(x, y, z, out var bytes) || state.Compute.Signature != metadata.Root ||
            !IsRootSignature(metadata.Root) || state.Compute.Tables.Count != 1 ||
            state.Compute.Constants.Count != 0 || state.Compute.Views.Count != 0 ||
            state.MemoryBoundaries.Count >= MaximumMemoryOperations)
        {
            return RejectColorLutDispatch("buffer initialization dispatch or root contract differs");
        }

        // The native table offsets are not desktop descriptor indices. Until the full console root
        // ABI is decoded, allow only the independently captured serialized root layout.
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(RootSignatureBlob(metadata.Root), digest);

        if (!digest.SequenceEqual(NativeBufferInitializationRoot) ||
            !state.Compute.Tables.TryGetValue(plan.Structured.Slot, out var table) ||
            !TryBufferInitializationHandle(table, plan.Structured, out var structuredHandle) ||
            !TryBufferInitializationHandle(table, plan.Scalar, out var scalarHandle) ||
            !TryResolveNativeBufferInitializationTarget(structuredHandle, bytes, true, out var structured) ||
            !TryResolveNativeBufferInitializationTarget(scalarHandle, sizeof(uint), false, out var scalar) ||
            !NativeBufferInitializationDisjoint(structured, scalar))
        {
            return RejectColorLutDispatch("buffer initialization root, UAV extent, backing, or alias contract differs");
        }

        state.RetainObject(structured.Resource);
        state.RetainObject(scalar.Resource);
        var boundary = new NativeBufferInitializationBoundary(plan, structured, scalar);
        SealMemoryBoundary(self, state, null, null, new DeferredCopy(0, 0, 0, BufferInitialization: boundary));
        TraceGraphicsSuccess(
            $"[graphics] IRX-BUFFER-INIT RECORDED: groups={x}x{y}x{z}; bytes={bytes + 4}; CPU-backed ordered stores.");

        return true;
    }

    private static bool TryBufferInitializationHandle(ulong table, NativeResourceBinding binding, out ulong handle)
    {
        handle = 0;

        if (!binding.TryGetTableByteOffset(out var offset) || table == 0 || table > (ulong)nint.MaxValue ||
            (ulong)nint.MaxValue - table < (ulong)sizeof(DescriptorToken) ||
            offset > (ulong)nint.MaxValue - table - (ulong)sizeof(DescriptorToken))
        {
            return false;
        }

        handle = table + offset;

        return true;
    }

    private static bool TryResolveNativeBufferInitializationTarget(ulong handle, int bytes, bool structured,
        out NativeBufferInitializationTarget target)
    {
        target = default;

        if (!TryReadMappingRecord(handle, out DescriptorToken token) || token.Tag != DescriptorTag || token.Kind != 19)
        {
            return false;
        }

        DescriptorMetadata? metadata;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(token.Id, out metadata);
        }

        if (metadata is not { Kind: 19, Counter: 0, Extra: null } ||
            metadata.Description is not { Length: 40 } view ||
            !IsResource(metadata.Resource) || bytes <= 0 || (bytes & 3) != 0 ||
            ReadDescriptorUInt32(view, 0) != (structured ? 0U : 42U) ||
            ReadDescriptorUInt32(view, 4) != 1 || BinaryPrimitives.ReadUInt64LittleEndian(view.AsSpan(8)) != 0 ||
            ReadDescriptorUInt32(view, 16) != (uint)(bytes / (structured ? 8 : 4)) ||
            ReadDescriptorUInt32(view, 20) != (structured ? 8U : 0U) ||
            BinaryPrimitives.ReadUInt64LittleEndian(view.AsSpan(24)) != 0 || ReadDescriptorUInt32(view, 32) != 0)
        {
            return false;
        }

        var resource = (ResourceObject*)metadata.Resource;
        target = new NativeBufferInitializationTarget(handle, token.Id, metadata.Resource, metadata.ResourceGeneration,
            resource->Address, bytes);

        return NativeBufferInitializationStillBacked(target);
    }

    private static bool NativeBufferInitializationStillBacked(in NativeBufferInitializationTarget target)
    {
        if (!IsResource(target.Resource) || target.Address == 0 || (target.Address & 3U) != 0 || target.Bytes <= 0 ||
            target.Address > (ulong)nint.MaxValue - (uint)target.Bytes)
        {
            return false;
        }

        var resource = (ResourceObject*)target.Resource;
        var desc = resource->Description;

        return resource->Generation == target.Generation && resource->Address == target.Address &&
               resource->HostResource == 0 && resource->HostWriterQueue == 0 &&
               desc.Dimension == 1 && desc.Format == 0 && desc.Width == (ulong)target.Bytes &&
               desc.Height == 1 && desc.DepthOrArraySize == 1 && desc.MipLevels == 1 &&
               desc.SampleCount == 1 && desc.SampleQuality == 0 && desc.Layout == 1 && desc.Flags == 4;
    }

    private static bool NativeBufferInitializationDisjoint(in NativeBufferInitializationTarget a,
        in NativeBufferInitializationTarget b)
    {
        return a.Resource != b.Resource
               && (a.Address + (uint)a.Bytes <= b.Address || b.Address + (uint)b.Bytes <= a.Address);
    }

    private static void ExecuteNativeBufferInitialization(nint queue, NativeBufferInitializationBoundary boundary)
    {
        if (queue == 0 ||
            !TryResolveNativeBufferInitializationTarget(boundary.Structured.Handle, boundary.Structured.Bytes, true,
                out var structured) ||
            !TryResolveNativeBufferInitializationTarget(boundary.Scalar.Handle, sizeof(uint), false, out var scalar) ||
            structured != boundary.Structured || scalar != boundary.Scalar
            || !NativeBufferInitializationDisjoint(structured, scalar))
        {
            throw new InvalidOperationException("Buffer initialization descriptors changed before ordered submission.");
        }

        // No host allocation may appear between revalidation and publication. Both buffers are complete
        // CPU-authoritative writes, never a host-to-guest synchronization or an inferred GPU writer.
        lock (HostResourceGate)
        {
            if (!NativeBufferInitializationStillBacked(structured) || !NativeBufferInitializationStillBacked(scalar))
            {
                throw new InvalidOperationException("Buffer initialization backing changed before publication.");
            }

            Span<byte> scratch = stackalloc byte[4096];
            Span<byte> scalarBytes = stackalloc byte[sizeof(uint)];

            // Preflight both ranges; a failed write still terminates rather than publishing a successful dispatch.
            if (!TryReadGuestMemory(scalar.Address, scalarBytes))
            {
                throw new InvalidOperationException("Buffer initialization scalar backing is unreadable.");
            }

            for (var offset = 0; offset < structured.Bytes; offset += scratch.Length)
            {
                var count = Math.Min(scratch.Length, structured.Bytes - offset);

                if (!TryReadGuestMemory(structured.Address + (uint)offset, scratch[..count]))
                {
                    throw new InvalidOperationException("Buffer initialization structured backing is unreadable.");
                }
            }

            boundary.Plan.FillStructured(scratch);
            BinaryPrimitives.WriteUInt32LittleEndian(scalarBytes, boundary.Plan.ScalarWord);
            PublishNativeBufferInitializationBytes(scalar.Address, scalarBytes);

            for (var offset = 0; offset < structured.Bytes; offset += scratch.Length)
            {
                var count = Math.Min(scratch.Length, structured.Bytes - offset);
                PublishNativeBufferInitializationBytes(structured.Address + (uint)offset, scratch[..count]);
            }
        }

        Interlocked.Increment(ref _dispatches);
        TraceGraphicsSuccess(
            $"[graphics] IRX-BUFFER-INIT COMPLETED: {structured.Bytes + scalar.Bytes} guest-backed bytes; CPU stores; GPU dispatch=False.");
    }

    private static void PublishNativeBufferInitializationBytes(ulong address, ReadOnlySpan<byte> bytes)
    {
        fixed (byte* source = bytes)
        {
            nuint written = 0;

            if (WriteProcessMemory(-1, (void*)(nuint)address, source, (nuint)bytes.Length, &written) == 0 ||
                written != (nuint)bytes.Length)
            {
                throw new InvalidOperationException("Buffer initialization guest publication failed.");
            }
        }
    }

    private sealed record BufferInitializationClassification(NativeBufferInitializationPlan? Plan);
}
