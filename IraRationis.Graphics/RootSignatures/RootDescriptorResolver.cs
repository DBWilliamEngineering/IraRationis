// /*
//  * @file RootDescriptorResolver.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\RootSignatures\RootDescriptorResolver.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Buffers.Binary;
using IraRationis.Graphics.RootSignatures.Models;

namespace IraRationis.Graphics.RootSignatures;

internal static class RootDescriptorResolver
{
    private const uint MaximumParameters = 64;

    private const uint MaximumRanges = 4096;

    private const uint MaximumRootConstantWords = 64;

    private const ulong MaximumDescriptors = 1UL << 32;

    private const uint AllShaderVisibility = 0;

    private const uint DescriptorTableParameter = 0;

    private const uint ConstantWordsParameter = 1;

    private const uint UavRange = 1;

    private const uint StaticSamplerBytes = 52;

    private const uint MaximumStaticSamplers = 2048;

    private const int StaticSamplerRegisterOffset = 40;

    private const int StaticSamplerSpaceOffset = 44;

    private const int StaticSamplerVisibilityOffset = 48;

    private static uint Word(
        ReadOnlySpan<byte> bytes,
        int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[offset..]);
    }

    private static bool Fits(
        ReadOnlySpan<byte> bytes,
        uint offset,
        ulong length)
    {
        return offset <= (uint)bytes.Length && length <= (ulong)bytes.Length - offset;
    }

    private static bool TryGetRoot(
        ReadOnlySpan<byte> blob,
        out ReadOnlySpan<byte> root)
    {
        root = default(ReadOnlySpan<byte>);

        if (blob.Length < 36
            || !blob[..4]
                .SequenceEqual(other: "DXBC"u8)
            || Word(
                bytes: blob,
                offset: 24)
            != (uint)blob.Length)
        {
            return false;
        }

        var count = Word(
            bytes: blob,
            offset: 28);

        if (count is 0 or > 64
            || !Fits(
                bytes: blob,
                offset: 32,
                length: count * 4UL))
        {
            return false;
        }

        for (var i = 0; i < (int)count; i++)
        {
            var offset = Word(
                bytes: blob,
                offset: 32 + i * 4);

            if (offset < 32 + count * 4
                || !Fits(
                    bytes: blob,
                    offset: offset,
                    length: 8))
            {
                return false;
            }

            var chunk = blob[(int)offset..];

            var length = Word(
                bytes: chunk,
                offset: 4);

            if (!Fits(
                    bytes: chunk,
                    offset: 8,
                    length: length))
            {
                return false;
            }

            if (!chunk[..4]
                    .SequenceEqual(other: "RTS0"u8))
            {
                continue;
            }

            if (!root.IsEmpty || length < 24)
            {
                return false;
            }

            root = chunk.Slice(
                start: 8,
                length: (int)length);
        }

        return !root.IsEmpty
            && Word(
                bytes: root,
                offset: 0) is 1 or 2;
    }

    private static bool AllowsStage(
        ReadOnlySpan<byte> root,
        uint visibility)
    {
        var denyFlag = visibility switch
        {
            >= 1 and <= 5 => 1U << (int)visibility,
            6 => 0x100U,
            7 => 0x200U,
            var _ => 0U
        };

        var flags = Word(
            bytes: root,
            offset: 20);

        return visibility <= 7 && (flags & (denyFlag | 0x80U)) == 0;
    }

    // Visibility 0 requests ALL (including compute); 1..7 request a particular graphics stage.
    // Range kind follows D3D12: SRV=0, UAV=1, CBV=2, sampler=3.
    // Root descriptors and bindless/direct-indexed resources are intentionally not inferred.
    internal static bool TryResolve(
        ReadOnlySpan<byte> blob,
        uint kind,
        uint register,
        uint space,
        uint visibility,
        out RootTableBinding binding)
    {
        return TryResolve(
            blob: blob,
            kind: kind,
            register: register,
            declarationFirst: register,
            declarationLast: register,
            space: space,
            visibility: visibility,
            binding: out binding);
    }

    internal static bool TryResolveComputeRange(
        ReadOnlySpan<byte> blob,
        uint kind,
        uint register,
        uint firstRegister,
        uint lastRegister,
        uint space,
        out RootTableBinding binding)
    {
        return TryResolve(
            blob: blob,
            kind: kind,
            register: register,
            declarationFirst: firstRegister,
            declarationLast: lastRegister,
            space: space,
            visibility: AllShaderVisibility,
            binding: out binding);
    }

    private static bool TryResolve(
        ReadOnlySpan<byte> blob,
        uint kind,
        uint register,
        uint declarationFirst,
        uint declarationLast,
        uint space,
        uint visibility,
        out RootTableBinding binding)
    {
        binding = default(RootTableBinding);

        if (kind > 3
            || visibility > 7
            || register < declarationFirst
            || register > declarationLast
            || !TryGetRoot(
                blob: blob,
                root: out var root)
            || !AllowsStage(
                root: root,
                visibility: visibility))
        {
            return false;
        }

        return TryResolveTable(
            root: root,
            kind: kind,
            register: register,
            declarationFirst: declarationFirst,
            declarationLast: declarationLast,
            space: space,
            visibility: visibility,
            binding: out binding);
    }

    // Native table metadata has no HLSL register-space field. Require the exact
    // independently decoded slot, descriptor index, kind and register instead of
    // assuming space zero. Ordinary shader register resolution stays unchanged.
    internal static bool MatchesComputeTableCoordinate(ReadOnlySpan<byte> blob, uint kind,
        uint register, uint slot, uint index)
    {
        return kind <= 2 && slot < MaximumParameters
            && TryGetRoot(blob, out var root) && AllowsStage(root, AllShaderVisibility)
            && TryResolveTable(root, kind, register, register, register, null,
                AllShaderVisibility, out _, slot, index);
    }

    private static bool TryResolveTable(
        ReadOnlySpan<byte> root,
        uint kind,
        uint register,
        uint declarationFirst,
        uint declarationLast,
        uint? space,
        uint visibility,
        out RootTableBinding binding,
        uint? requiredSlot = null,
        uint? requiredIndex = null)
    {
        binding = default(RootTableBinding);

        var version = Word(
            bytes: root,
            offset: 0);

        var count = Word(
            bytes: root,
            offset: 4);

        var parameters = Word(
            bytes: root,
            offset: 8);

        if (count > MaximumParameters
            || !Fits(
                bytes: root,
                offset: parameters,
                length: count * 12UL))
        {
            return false;
        }

        var rangeBytes = version == 1
            ? 20
            : 24;

        var matched = false;
        var remaining = MaximumRanges;

        for (var parameter = 0U; parameter < count; parameter++)
        {
            var entry = root[(int)(parameters + parameter * 12)..];

            var type = Word(
                bytes: entry,
                offset: 0);

            var stage = Word(
                bytes: entry,
                offset: 4);

            var body = Word(
                bytes: entry,
                offset: 8);

            if (stage > 7
                || type > 4
                || !Fits(
                    bytes: root,
                    offset: body,
                    length: type == 1 || (type != 0 && version == 2)
                        ? 12UL
                        : 8UL))
            {
                return false;
            }

            if (type != 0)
            {
                continue;
            }

            var table = root[(int)body..];

            var ranges = Word(
                bytes: table,
                offset: 0);

            var offset = Word(
                bytes: table,
                offset: 4);

            if (ranges == 0
                || ranges > remaining
                || !Fits(
                    bytes: root,
                    offset: offset,
                    length: (ulong)ranges * (uint)rangeBytes))
            {
                return false;
            }

            remaining -= ranges;

            ulong next = 0;
            ulong highest = 0;
            bool? samplerTable = null;

            for (var i = 0U; i < ranges; i++)
            {
                var range = root[(int)(offset + i * (uint)rangeBytes)..];

                var rangeKind = Word(
                    bytes: range,
                    offset: 0);

                var descriptors = Word(
                    bytes: range,
                    offset: 4);

                var firstRegister = Word(
                    bytes: range,
                    offset: 8);

                var rangeSpace = Word(
                    bytes: range,
                    offset: 12);

                var explicitOffset = Word(
                    bytes: range,
                    offset: rangeBytes - 4);

                var sampler = rangeKind == 3;

                if (rangeKind > 3 || descriptors == 0 || (samplerTable.HasValue && samplerTable.Value != sampler))
                {
                    return false;
                }

                samplerTable = sampler;

                var start =
                    explicitOffset == uint.MaxValue
                        ? next
                        : explicitOffset;

                // Conservative: ordered nonoverlapping table ranges, no range after an unbounded range.
                var length =
                    descriptors == uint.MaxValue
                        ? MaximumDescriptors - start
                        : descriptors;

                if (start >= MaximumDescriptors
                    || start < highest
                    || length == 0
                    || length > MaximumDescriptors - start
                    || (descriptors == uint.MaxValue && i + 1 != ranges)
                    || (descriptors != uint.MaxValue && (ulong)firstRegister + descriptors > MaximumDescriptors))
                {
                    return false;
                }

                next = start + length;
                highest = next;

                if ((stage != 0 && stage != visibility)
                    || rangeKind != kind
                    || (space.HasValue && rangeSpace != space.Value)
                    || (requiredSlot.HasValue && parameter != requiredSlot.Value)
                    || register < firstRegister)
                {
                    continue;
                }

                var delta = (ulong)register - firstRegister;

                if (delta >= length || (requiredIndex.HasValue && start + delta != requiredIndex.Value))
                {
                    continue;
                }

                if (matched || declarationFirst < firstRegister || (ulong)declarationLast - firstRegister >= length)
                {
                    binding = default(RootTableBinding);

                    return false;
                }

                binding =
                    new RootTableBinding(
                        Parameter: parameter,
                        DescriptorIndex: (uint)(start + delta),
                        RangeKind: rangeKind);

                matched = true;
            }
        }

        return matched;
    }

    internal static bool HasSingleComputeUavTable(
        ReadOnlySpan<byte> blob,
        uint tableSlot,
        uint? constantSlot)
    {
        var parameterCount = constantSlot.HasValue
            ? 2U
            : 1U;

        if (!TryGetRoot(
                blob: blob,
                root: out var root)
            || !AllowsStage(
                root: root,
                visibility: AllShaderVisibility)
            || Word(
                bytes: root,
                offset: 4)
            != parameterCount
            || !TryReadComputeParameter(
                root: root,
                slot: tableSlot,
                type: DescriptorTableParameter,
                length: 8,
                data: out var table)
            || (constantSlot is { } slot
                && (!TryReadComputeParameter(
                        root: root,
                        slot: slot,
                        type: ConstantWordsParameter,
                        length: 12,
                        data: out var constants)
                    || Word(
                        bytes: constants,
                        offset: 8)
                    != 1)))
        {
            return false;
        }

        var ranges = Word(
            bytes: table,
            offset: 0);

        var offset = Word(
            bytes: table,
            offset: 4);

        var rangeBytes = Word(
                bytes: root,
                offset: 0)
            == 1
                ? 20U
                : 24U;

        if (ranges is 0 or > MaximumRanges
            || !Fits(
                bytes: root,
                offset: offset,
                length: (ulong)ranges * rangeBytes))
        {
            return false;
        }

        ReadOnlySpan<byte> uav = default;

        for (var index = 0U; index < ranges; index++)
        {
            var range = root[(int)(offset + index * rangeBytes)..];

            if (Word(
                    bytes: range,
                    offset: 0)
                != UavRange)
            {
                continue;
            }

            if (!uav.IsEmpty
                || Word(
                    bytes: range,
                    offset: 4)
                != 1)
            {
                return false;
            }

            uav = range;
        }

        if (uav.IsEmpty)
        {
            return false;
        }

        var register = Word(
            bytes: uav,
            offset: 8);

        return TryResolveTable(
                root: root,
                kind: UavRange,
                register: register,
                declarationFirst: register,
                declarationLast: register,
                space: Word(
                    bytes: uav,
                    offset: 12),
                visibility: AllShaderVisibility,
                binding: out var binding)
            && binding.Parameter == tableSlot;
    }

    internal static bool HasComputeConstants(
        ReadOnlySpan<byte> blob,
        uint slot,
        uint register,
        uint space,
        uint words)
    {
        return words is > 0 and <= MaximumRootConstantWords
            && TryGetRoot(
                blob: blob,
                root: out var root)
            && AllowsStage(
                root: root,
                visibility: AllShaderVisibility)
            && TryReadComputeParameter(
                root: root,
                slot: slot,
                type: ConstantWordsParameter,
                length: 3 * sizeof(uint),
                data: out var parameter)
            && Word(
                bytes: parameter,
                offset: 0)
            == register
            && Word(
                bytes: parameter,
                offset: sizeof(uint))
            == space
            && Word(
                bytes: parameter,
                offset: 2 * sizeof(uint))
            == words;
    }

    internal static bool HasComputeRootView(
        ReadOnlySpan<byte> blob,
        uint slot,
        uint rangeKind,
        uint register,
        uint space)
    {
        if (rangeKind > 2
            || !TryGetRoot(
                blob: blob,
                root: out var root)
            || !AllowsStage(
                root: root,
                visibility: AllShaderVisibility))
        {
            return false;
        }

        var descriptorParameter = rangeKind == 2
            ? 2U
            : 3 + rangeKind;

        var descriptorBytes = Word(
                bytes: root,
                offset: 0)
            == 1
                ? 2U * sizeof(uint)
                : 3U * sizeof(uint);

        return TryReadComputeParameter(
                root: root,
                slot: slot,
                type: descriptorParameter,
                length: descriptorBytes,
                data: out var parameter)
            && Word(
                bytes: parameter,
                offset: 0)
            == register
            && Word(
                bytes: parameter,
                offset: sizeof(uint))
            == space;
    }

    internal static bool IsComputeRoot(
        ReadOnlySpan<byte> blob)
    {
        return TryGetRoot(
                blob: blob,
                root: out var root)
            && AllowsStage(
                root: root,
                visibility: AllShaderVisibility)
            && Word(
                bytes: root,
                offset: 4)
            <= MaximumParameters
            && Fits(
                bytes: root,
                offset: Word(
                    bytes: root,
                    offset: 8),
                length: Word(
                    bytes: root,
                    offset: 4)
                * 12UL);
    }

    internal static bool HasComputeStaticSampler(
        ReadOnlySpan<byte> blob,
        uint register,
        uint space)
    {
        return TryGetRoot(
                blob: blob,
                root: out var root)
            && AllowsStage(
                root: root,
                visibility: AllShaderVisibility)
            && TryGetStaticSampler(
                root: root,
                register: register,
                space: space,
                visibility: AllShaderVisibility,
                match: out var _);
    }

    private static bool TryReadComputeParameter(
        ReadOnlySpan<byte> root,
        uint slot,
        uint type,
        uint length,
        out ReadOnlySpan<byte> data)
    {
        data = default(ReadOnlySpan<byte>);

        var parameters = Word(
            bytes: root,
            offset: 8);

        if (slot
            >= Word(
                bytes: root,
                offset: 4)
            || !Fits(
                bytes: root,
                offset: parameters,
                length: (slot + 1UL) * 12))
        {
            return false;
        }

        var entry = root[(int)(parameters + slot * 12)..];

        var body = Word(
            bytes: entry,
            offset: 8);

        if (Word(
                bytes: entry,
                offset: 0)
            != type
            || Word(
                bytes: entry,
                offset: 4)
            != AllShaderVisibility
            || !Fits(
                bytes: root,
                offset: body,
                length: length))
        {
            return false;
        }

        data = root.Slice(
            start: (int)body,
            length: (int)length);

        return true;
    }

    internal static bool TryAddress(
        RootTableBinding binding,
        ulong tableBase,
        uint stride,
        out ulong address)
    {
        address = 0;

        if (tableBase == 0 || stride == 0 || tableBase % stride != 0 || tableBase > (ulong)nint.MaxValue)
        {
            return false;
        }

        var offset = (ulong)binding.DescriptorIndex * stride;

        if (offset > (ulong)nint.MaxValue - tableBase || stride > (ulong)nint.MaxValue - tableBase - offset)
        {
            return false;
        }

        address = tableBase + offset;

        return true;
    }

    internal static bool HasPointClampSampler(
        ReadOnlySpan<byte> blob,
        uint register,
        uint space,
        uint visibility)
    {
        return TryGetRoot(
                blob: blob,
                root: out var root)
            && AllowsStage(
                root: root,
                visibility: visibility)
            && TryGetStaticSampler(
                root: root,
                register: register,
                space: space,
                visibility: visibility,
                match: out var sampler)
            && Word(
                bytes: sampler,
                offset: 0)
            == 0
            && Word(
                bytes: sampler,
                offset: 4)
            == 3
            && Word(
                bytes: sampler,
                offset: 8)
            == 3
            && Word(
                bytes: sampler,
                offset: 12)
            == 3
            && Word(
                bytes: sampler,
                offset: 16)
            == 0
            && Word(
                bytes: sampler,
                offset: 32)
            == 0
            && float.IsFinite(
                f: BitConverter.UInt32BitsToSingle(
                    value: Word(
                        bytes: sampler,
                        offset: 36)))
            && BitConverter.UInt32BitsToSingle(
                value: Word(
                    bytes: sampler,
                    offset: 36))
            >= 0;
    }

    private static bool TryGetStaticSampler(
        ReadOnlySpan<byte> root,
        uint register,
        uint space,
        uint visibility,
        out ReadOnlySpan<byte> match)
    {
        match = default(ReadOnlySpan<byte>);

        var count = Word(
            bytes: root,
            offset: 12);

        var offset = Word(
            bytes: root,
            offset: 16);

        if (count > MaximumStaticSamplers
            || !Fits(
                bytes: root,
                offset: offset,
                length: (ulong)count * StaticSamplerBytes))
        {
            return false;
        }

        for (var index = 0U; index < count; index++)
        {
            var sampler = root.Slice(
                start: (int)(offset + index * StaticSamplerBytes),
                length: (int)StaticSamplerBytes);

            var stage = Word(
                bytes: sampler,
                offset: StaticSamplerVisibilityOffset);

            if (Word(
                    bytes: sampler,
                    offset: StaticSamplerRegisterOffset)
                != register
                || Word(
                    bytes: sampler,
                    offset: StaticSamplerSpaceOffset)
                != space
                || (stage != AllShaderVisibility && stage != visibility))
            {
                continue;
            }

            if (!match.IsEmpty)
            {
                match = default(ReadOnlySpan<byte>);

                return false;
            }

            match = sampler;
        }

        return !match.IsEmpty;
    }

    internal static void Verify()
    {
        // Authored root: pixel table with CBV at offset 2, SRV range appended at 4,
        // plus a vertex-only table with the same SRV register. Both v1 and v1.1.
        foreach (var version in new uint[] { 1, 2 })
        {
            var rangeBytes = version == 1
                ? 20
                : 24;

            var root = new byte[64 + rangeBytes * 3];

            Write(
                at: 0,
                value: version);

            Write(
                at: 4,
                value: 2);

            Write(
                at: 8,
                value: 24);

            Write(
                at: 28,
                value: 5);

            Write(
                at: 32,
                value: 48);

            Write(
                at: 40,
                value: 1);

            Write(
                at: 44,
                value: 56);

            Write(
                at: 48,
                value: 2);

            Write(
                at: 52,
                value: 64);

            Write(
                at: 56,
                value: 1);

            Write(
                at: 60,
                value: (uint)(64 + 2 * rangeBytes));

            Write(
                at: 64,
                value: 2);

            Write(
                at: 68,
                value: 2);

            Write(
                at: 72,
                value: 27);

            Write(
                at: 76,
                value: 1);

            Write(
                at: 64 + rangeBytes - 4,
                value: 2);

            var second = 64 + rangeBytes;

            Write(
                at: second + 4,
                value: 8);

            Write(
                at: second + 8,
                value: 252);

            Write(
                at: second + 12,
                value: 1);

            Write(
                at: second + rangeBytes - 4,
                value: uint.MaxValue);

            var third = second + rangeBytes;

            Write(
                at: third + 4,
                value: 1);

            Write(
                at: third + 8,
                value: 255);

            Write(
                at: third + 12,
                value: 1);

            var bytes = Wrap();

            if (!TryResolve(
                    blob: bytes,
                    kind: 0,
                    register: 255,
                    space: 1,
                    visibility: 5,
                    binding: out var ps)
                || ps
                != new RootTableBinding(
                    Parameter: 0,
                    DescriptorIndex: 7,
                    RangeKind: 0)
                || !TryResolve(
                    blob: bytes,
                    kind: 0,
                    register: 255,
                    space: 1,
                    visibility: 1,
                    binding: out var vs)
                || vs
                != new RootTableBinding(
                    Parameter: 1,
                    DescriptorIndex: 0,
                    RangeKind: 0)
                || !TryResolve(
                    blob: bytes,
                    kind: 2,
                    register: 28,
                    space: 1,
                    visibility: 5,
                    binding: out var cb)
                || cb.DescriptorIndex != 3
                || TryResolve(
                    blob: bytes,
                    kind: 0,
                    register: 255,
                    space: 1,
                    visibility: 0,
                    binding: out var _)
                || TryResolve(
                    blob: bytes,
                    kind: 0,
                    register: 255,
                    space: 2,
                    visibility: 5,
                    binding: out var _)
                || TryResolve(
                    blob: bytes.AsSpan(
                        start: 0,
                        length: bytes.Length - 1),
                    kind: 0,
                    register: 255,
                    space: 1,
                    visibility: 5,
                    binding: out var _)
                || !TryAddress(
                    binding: ps,
                    tableBase: 0x1000,
                    stride: 32,
                    address: out var address)
                || address != 0x10E0
                || TryAddress(
                    binding: ps,
                    tableBase: (ulong)nint.MaxValue - 31,
                    stride: 32,
                    address: out var _))
            {
                throw new InvalidOperationException(message: "Root descriptor resolution regression failed.");
            }

            // Authored compute UAV in space 1. A native descriptor location is
            // admissible only when the independently serialized range agrees.
            Write(at: 28, value: 0);
            Write(at: second, value: 1);
            var compute = Wrap();
            if (!MatchesComputeTableCoordinate(compute, 1, 255, 0, 7)
                || MatchesComputeTableCoordinate(compute, 1, 255, 0, 6)
                || MatchesComputeTableCoordinate(compute, 1, 255, 1, 7)
                || MatchesComputeTableCoordinate(compute, 0, 255, 0, 7)
                || MatchesComputeTableCoordinate(compute, 1, 254, 0, 7)
                || MatchesComputeTableCoordinate(compute.AsSpan(0, compute.Length - 1), 1, 255, 0, 7)
                || TryResolve(compute, 1, 255, 0, 0, out _)
                || !TryResolve(compute, 1, 255, 1, 0, out var exact)
                || exact.DescriptorIndex != 7)
            {
                throw new InvalidOperationException("Compute native table coordinate contract failed.");
            }
            Write(at: second + 12, value: 2);
            if (!MatchesComputeTableCoordinate(Wrap(), 1, 255, 0, 7))
            {
                throw new InvalidOperationException("Nonzero register space incorrectly rejected.");
            }
            Write(at: second + rangeBytes - 4, value: 3);
            if (MatchesComputeTableCoordinate(Wrap(), 1, 255, 0, 6))
            {
                throw new InvalidOperationException("Overlapping native table coordinates accepted.");
            }
            Write(at: second + rangeBytes - 4, value: uint.MaxValue);
            Write(at: second + 12, value: 1);
            Write(at: second, value: 0);
            Write(at: 28, value: 5);

            Write(
                at: 40,
                value: 5); // overlapping visibility, ambiguous SRV

            if (TryResolve(
                    blob: Wrap(),
                    kind: 0,
                    register: 255,
                    space: 1,
                    visibility: 5,
                    binding: out var _))
            {
                throw new InvalidOperationException(message: "Ambiguous root descriptor accepted.");
            }

            Write(
                at: 40,
                value: 1);

            Write(
                at: second + rangeBytes - 4,
                value: 3); // overlaps CBV table storage

            if (TryResolve(
                    blob: Wrap(),
                    kind: 0,
                    register: 255,
                    space: 1,
                    visibility: 5,
                    binding: out var _))
            {
                throw new InvalidOperationException(message: "Overlapping root table ranges accepted.");
            }

            Write(
                at: second + rangeBytes - 4,
                value: uint.MaxValue);

            Write(
                at: second + 4,
                value: uint.MaxValue);

            if (!TryResolve(
                    blob: Wrap(),
                    kind: 0,
                    register: 300,
                    space: 1,
                    visibility: 5,
                    binding: out var unbounded)
                || unbounded.DescriptorIndex != 52)
            {
                throw new InvalidOperationException(message: "Unbounded root descriptor range refused.");
            }

            Write(
                at: 20,
                value: 0x20);

            if (TryResolve(
                    blob: Wrap(),
                    kind: 0,
                    register: 255,
                    space: 1,
                    visibility: 5,
                    binding: out var _))
            {
                throw new InvalidOperationException(message: "Denied pixel stage root access accepted.");
            }

            Write(
                at: 20,
                value: 0);

            var samplerOffset = root.Length;

            Array.Resize(
                array: ref root,
                newSize: samplerOffset + 52);

            Write(
                at: 12,
                value: 1);

            Write(
                at: 16,
                value: (uint)samplerOffset);

            Write(
                at: samplerOffset + 4,
                value: 3);

            Write(
                at: samplerOffset + 8,
                value: 3);

            Write(
                at: samplerOffset + 12,
                value: 3);

            Write(
                at: samplerOffset + 36,
                value: 0x7f7fffff);

            Write(
                at: samplerOffset + 48,
                value: 5);

            if (!HasPointClampSampler(
                    blob: Wrap(),
                    register: 0,
                    space: 0,
                    visibility: 5)
                || HasPointClampSampler(
                    blob: Wrap(),
                    register: 0,
                    space: 0,
                    visibility: 1))
            {
                throw new InvalidOperationException(message: "Point/clamp sampler visibility contract failed.");
            }

            Write(
                at: samplerOffset + 4,
                value: 1);

            if (HasPointClampSampler(
                    blob: Wrap(),
                    register: 0,
                    space: 0,
                    visibility: 5))
            {
                throw new InvalidOperationException(message: "Wrap sampler mistaken for point/clamp sampler.");
            }

            continue;

            void Write(
                int at,
                uint value)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(
                    destination: root.AsSpan(start: at),
                    value: value);
            }

            //Loc Func Wrap
            byte[] Wrap()
            {
                var blob = new byte[44 + root.Length];
                "DXBC"u8.CopyTo(destination: blob);
                "RTS0"u8.CopyTo(destination: blob.AsSpan(start: 36));

                BinaryPrimitives.WriteUInt32LittleEndian(
                    destination: blob.AsSpan(start: 24),
                    value: (uint)blob.Length);

                BinaryPrimitives.WriteUInt32LittleEndian(
                    destination: blob.AsSpan(start: 28),
                    value: 1);

                BinaryPrimitives.WriteUInt32LittleEndian(
                    destination: blob.AsSpan(start: 32),
                    value: 36);

                BinaryPrimitives.WriteUInt32LittleEndian(
                    destination: blob.AsSpan(start: 40),
                    value: (uint)root.Length);

                root.CopyTo(
                    array: blob,
                    index: 44);

                return blob;
            }
        }

        Console.WriteLine(
            value:
            "[graphics-probe] Versioned root table resolution, register spaces, offsets and bounds passed (CPU only).");
    }
}
