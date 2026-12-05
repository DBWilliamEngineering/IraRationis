// SPDX-License-Identifier: GPL-3.0-or-later
// Authored IRX resolver for serialized D3D12 root descriptor tables.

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

    private static uint Word(ReadOnlySpan<byte> bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
    }

    private static bool Fits(ReadOnlySpan<byte> bytes, uint offset, ulong length)
    {
        return offset <= (uint)bytes.Length && length <= (ulong)bytes.Length - offset;
    }

    private static bool TryGetRoot(ReadOnlySpan<byte> blob, out ReadOnlySpan<byte> root)
    {
        root = default;

        if (blob.Length < 36 || !blob[..4].SequenceEqual("DXBC"u8) || Word(blob, 24) != (uint)blob.Length)
        {
            return false;
        }

        var count = Word(blob, 28);

        if (count is 0 or > 64 || !Fits(blob, 32, count * 4UL))
        {
            return false;
        }

        for (var i = 0; i < (int)count; i++)
        {
            var offset = Word(blob, 32 + i * 4);

            if (offset < 32 + count * 4 || !Fits(blob, offset, 8))
            {
                return false;
            }

            var chunk = blob[(int)offset..];
            var length = Word(chunk, 4);

            if (!Fits(chunk, 8, length))
            {
                return false;
            }

            if (!chunk[..4].SequenceEqual("RTS0"u8))
            {
                continue;
            }

            if (!root.IsEmpty || length < 24)
            {
                return false;
            }

            root = chunk.Slice(8, (int)length);
        }

        return !root.IsEmpty && Word(root, 0) is 1 or 2;
    }

    private static bool AllowsStage(ReadOnlySpan<byte> root, uint visibility)
    {
        var denyFlag = visibility switch
        {
            >= 1 and <= 5 => 1U << (int)visibility,
            6 => 0x100U,
            7 => 0x200U,
            _ => 0U
        };

        var flags = Word(root, 20);

        return visibility <= 7 && (flags & (denyFlag | 0x80U)) == 0;
    }

    // Visibility 0 requests ALL (including compute); 1..7 request a particular graphics stage.
    // Range kind follows D3D12: SRV=0, UAV=1, CBV=2, sampler=3.
    // Root descriptors and bindless/direct-indexed resources are intentionally not inferred.
    internal static bool TryResolve(ReadOnlySpan<byte> blob, uint kind, uint register, uint space,
        uint visibility, out RootTableBinding binding)
    {
        return TryResolve(blob, kind, register, register, register, space, visibility, out binding);
    }

    internal static bool TryResolveComputeRange(ReadOnlySpan<byte> blob, uint kind, uint register,
        uint firstRegister, uint lastRegister, uint space, out RootTableBinding binding)
    {
        return TryResolve(blob, kind, register, firstRegister, lastRegister, space, AllShaderVisibility, out binding);
    }

    private static bool TryResolve(ReadOnlySpan<byte> blob, uint kind, uint register,
        uint declarationFirst, uint declarationLast, uint space, uint visibility, out RootTableBinding binding)
    {
        binding = default;

        if (kind > 3 || visibility > 7 || register < declarationFirst || register > declarationLast ||
            !TryGetRoot(blob, out var root) || !AllowsStage(root, visibility))
        {
            return false;
        }

        return TryResolveTable(root, kind, register, declarationFirst, declarationLast, space, visibility, out binding);
    }

    private static bool TryResolveTable(ReadOnlySpan<byte> root, uint kind, uint register,
        uint declarationFirst, uint declarationLast, uint space, uint visibility, out RootTableBinding binding)
    {
        binding = default;

        var version = Word(root, 0);
        var count = Word(root, 4);
        var parameters = Word(root, 8);

        if (count > MaximumParameters || !Fits(root, parameters, count * 12UL))
        {
            return false;
        }

        var rangeBytes = version == 1 ? 20 : 24;
        var matched = false;
        var remaining = MaximumRanges;

        for (var parameter = 0U; parameter < count; parameter++)
        {
            var entry = root[(int)(parameters + parameter * 12)..];
            var type = Word(entry, 0);
            var stage = Word(entry, 4);
            var body = Word(entry, 8);

            if (stage > 7
                || type > 4
                || !Fits(root, body, type == 1 || (type != 0 && version == 2)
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
            var ranges = Word(table, 0);
            var offset = Word(table, 4);

            if (ranges == 0
                || ranges > remaining
                || !Fits(root, offset, (ulong)ranges * (uint)rangeBytes))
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
                var rangeKind = Word(range, 0);
                var descriptors = Word(range, 4);
                var firstRegister = Word(range, 8);
                var rangeSpace = Word(range, 12);
                var explicitOffset = Word(range, rangeBytes - 4);
                var sampler = rangeKind == 3;

                if (rangeKind > 3 || descriptors == 0 || (samplerTable.HasValue && samplerTable.Value != sampler))
                {
                    return false;
                }

                samplerTable = sampler;

                var start =
                    explicitOffset == uint.MaxValue ? next : explicitOffset;

                // Conservative: ordered nonoverlapping table ranges, no range after an unbounded range.
                var length =
                    descriptors == uint.MaxValue ? MaximumDescriptors - start : descriptors;

                if (start >= MaximumDescriptors || start < highest || length == 0 || length > MaximumDescriptors - start
                    ||
                    (descriptors == uint.MaxValue && i + 1 != ranges) ||
                    (descriptors != uint.MaxValue && (ulong)firstRegister + descriptors > MaximumDescriptors))
                {
                    return false;
                }

                next = start + length;
                highest = next;

                if ((stage != 0 && stage != visibility) || rangeKind != kind || rangeSpace != space
                    || register < firstRegister)
                {
                    continue;
                }

                var delta = (ulong)register - firstRegister;

                if (delta >= length)
                {
                    continue;
                }

                if (matched || declarationFirst < firstRegister || (ulong)declarationLast - firstRegister >= length)
                {
                    binding = default;

                    return false;
                }

                binding =
                    new RootTableBinding(parameter, (uint)(start + delta), rangeKind);

                matched = true;
            }
        }

        return matched;
    }

    internal static bool HasSingleComputeUavTable(ReadOnlySpan<byte> blob, uint tableSlot, uint? constantSlot)
    {
        var parameterCount = constantSlot.HasValue ? 2U : 1U;

        if (!TryGetRoot(blob, out var root) || !AllowsStage(root, AllShaderVisibility) ||
            Word(root, 4) != parameterCount ||
            !TryReadComputeParameter(root, tableSlot, DescriptorTableParameter, 8, out var table) ||
            (constantSlot is { } slot && (!TryReadComputeParameter(root, slot, ConstantWordsParameter, 12,
                out var constants) || Word(constants, 8) != 1)))
        {
            return false;
        }

        var ranges = Word(table, 0);
        var offset = Word(table, 4);
        var rangeBytes = Word(root, 0) == 1 ? 20U : 24U;

        if (ranges is 0 or > MaximumRanges || !Fits(root, offset, (ulong)ranges * rangeBytes))
        {
            return false;
        }

        ReadOnlySpan<byte> uav = default;

        for (var index = 0U; index < ranges; index++)
        {
            var range = root[(int)(offset + index * rangeBytes)..];

            if (Word(range, 0) != UavRange)
            {
                continue;
            }

            if (!uav.IsEmpty || Word(range, 4) != 1)
            {
                return false;
            }

            uav = range;
        }

        if (uav.IsEmpty)
        {
            return false;
        }

        var register = Word(uav, 8);

        return TryResolveTable(root, UavRange, register, register, register, Word(uav, 12), AllShaderVisibility,
            out var binding) && binding.Parameter == tableSlot;
    }

    internal static bool HasComputeConstants(ReadOnlySpan<byte> blob, uint slot, uint register, uint space,
        uint words)
    {
        return words is > 0 and <= MaximumRootConstantWords && TryGetRoot(blob, out var root) &&
               AllowsStage(root, AllShaderVisibility) &&
               TryReadComputeParameter(root, slot, ConstantWordsParameter, 3 * sizeof(uint), out var parameter) &&
               Word(parameter, 0) == register && Word(parameter, sizeof(uint)) == space &&
               Word(parameter, 2 * sizeof(uint)) == words;
    }

    internal static bool HasComputeRootView(ReadOnlySpan<byte> blob, uint slot, uint rangeKind, uint register,
        uint space)
    {
        if (rangeKind > 2 || !TryGetRoot(blob, out var root) || !AllowsStage(root, AllShaderVisibility))
        {
            return false;
        }

        var descriptorParameter = rangeKind == 2 ? 2U : 3 + rangeKind;
        var descriptorBytes = Word(root, 0) == 1 ? 2U * sizeof(uint) : 3U * sizeof(uint);

        return TryReadComputeParameter(root, slot, descriptorParameter, descriptorBytes, out var parameter) &&
               Word(parameter, 0) == register && Word(parameter, sizeof(uint)) == space;
    }

    internal static bool IsComputeRoot(ReadOnlySpan<byte> blob)
    {
        return TryGetRoot(blob, out var root) && AllowsStage(root, AllShaderVisibility) &&
               Word(root, 4) <= MaximumParameters && Fits(root, Word(root, 8), Word(root, 4) * 12UL);
    }

    internal static bool HasComputeStaticSampler(ReadOnlySpan<byte> blob, uint register, uint space)
    {
        return TryGetRoot(blob, out var root) && AllowsStage(root, AllShaderVisibility) &&
               TryGetStaticSampler(root, register, space, AllShaderVisibility, out _);
    }

    private static bool TryReadComputeParameter(ReadOnlySpan<byte> root, uint slot, uint type, uint length,
        out ReadOnlySpan<byte> data)
    {
        data = default;
        var parameters = Word(root, 8);

        if (slot >= Word(root, 4) || !Fits(root, parameters, (slot + 1UL) * 12))
        {
            return false;
        }

        var entry = root[(int)(parameters + slot * 12)..];
        var body = Word(entry, 8);

        if (Word(entry, 0) != type || Word(entry, 4) != AllShaderVisibility || !Fits(root, body, length))
        {
            return false;
        }

        data = root.Slice((int)body, (int)length);

        return true;
    }

    internal static bool TryAddress(RootTableBinding binding, ulong tableBase, uint stride, out ulong address)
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

    internal static bool HasPointClampSampler(ReadOnlySpan<byte> blob, uint register, uint space, uint visibility)
    {
        return TryGetRoot(blob, out var root) && AllowsStage(root, visibility) &&
               TryGetStaticSampler(root, register, space, visibility, out var sampler) &&
               Word(sampler, 0) == 0 && Word(sampler, 4) == 3 && Word(sampler, 8) == 3 &&
               Word(sampler, 12) == 3 && Word(sampler, 16) == 0 && Word(sampler, 32) == 0 &&
               float.IsFinite(BitConverter.UInt32BitsToSingle(Word(sampler, 36))) &&
               BitConverter.UInt32BitsToSingle(Word(sampler, 36)) >= 0;
    }

    private static bool TryGetStaticSampler(ReadOnlySpan<byte> root, uint register, uint space, uint visibility,
        out ReadOnlySpan<byte> match)
    {
        match = default;
        var count = Word(root, 12);
        var offset = Word(root, 16);

        if (count > MaximumStaticSamplers || !Fits(root, offset, (ulong)count * StaticSamplerBytes))
        {
            return false;
        }

        for (var index = 0U; index < count; index++)
        {
            var sampler = root.Slice((int)(offset + index * StaticSamplerBytes), (int)StaticSamplerBytes);
            var stage = Word(sampler, StaticSamplerVisibilityOffset);

            if (Word(sampler, StaticSamplerRegisterOffset) != register || Word(sampler, StaticSamplerSpaceOffset) != space ||
                (stage != AllShaderVisibility && stage != visibility))
            {
                continue;
            }

            if (!match.IsEmpty)
            {
                match = default;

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
            var rangeBytes = version == 1 ? 20 : 24;
            var root = new byte[64 + rangeBytes * 3];

            Write(0, version);
            Write(4, 2);
            Write(8, 24);
            Write(28, 5);
            Write(32, 48);
            Write(40, 1);
            Write(44, 56);
            Write(48, 2);
            Write(52, 64);
            Write(56, 1);
            Write(60, (uint)(64 + 2 * rangeBytes));
            Write(64, 2);
            Write(68, 2);
            Write(72, 27);
            Write(76, 1);
            Write(64 + rangeBytes - 4, 2);
            var second = 64 + rangeBytes;
            Write(second + 4, 8);
            Write(second + 8, 252);
            Write(second + 12, 1);
            Write(second + rangeBytes - 4, uint.MaxValue);
            var third = second + rangeBytes;
            Write(third + 4, 1);
            Write(third + 8, 255);
            Write(third + 12, 1);

            var bytes = Wrap();

            if (!TryResolve(bytes, 0, 255, 1, 5, out var ps) || ps != new RootTableBinding(0, 7, 0) ||
                !TryResolve(bytes, 0, 255, 1, 1, out var vs) || vs != new RootTableBinding(1, 0, 0) ||
                !TryResolve(bytes, 2, 28, 1, 5, out var cb) || cb.DescriptorIndex != 3 ||
                TryResolve(bytes, 0, 255, 1, 0, out _) || TryResolve(bytes, 0, 255, 2, 5, out _) ||
                TryResolve(bytes.AsSpan(0, bytes.Length - 1), 0, 255, 1, 5, out _) ||
                !TryAddress(ps, 0x1000, 32, out var address) || address != 0x10E0 ||
                TryAddress(ps, (ulong)nint.MaxValue - 31, 32, out _))
            {
                throw new InvalidOperationException("Root descriptor resolution regression failed.");
            }

            Write(40, 5); // overlapping visibility, ambiguous SRV

            if (TryResolve(Wrap(), 0, 255, 1, 5, out _))
            {
                throw new InvalidOperationException("Ambiguous root descriptor accepted.");
            }

            Write(40, 1);
            Write(second + rangeBytes - 4, 3); // overlaps CBV table storage

            if (TryResolve(Wrap(), 0, 255, 1, 5, out _))
            {
                throw new InvalidOperationException("Overlapping root table ranges accepted.");
            }

            Write(second + rangeBytes - 4, uint.MaxValue);
            Write(second + 4, uint.MaxValue);

            if (!TryResolve(Wrap(), 0, 300, 1, 5, out var unbounded) || unbounded.DescriptorIndex != 52)
            {
                throw new InvalidOperationException("Unbounded root descriptor range refused.");
            }

            Write(20, 0x20);

            if (TryResolve(Wrap(), 0, 255, 1, 5, out _))
            {
                throw new InvalidOperationException("Denied pixel stage root access accepted.");
            }

            Write(20, 0);

            var samplerOffset = root.Length;

            Array.Resize(ref root, samplerOffset + 52);

            Write(12, 1);
            Write(16, (uint)samplerOffset);
            Write(samplerOffset + 4, 3);
            Write(samplerOffset + 8, 3);
            Write(samplerOffset + 12, 3);
            Write(samplerOffset + 36, 0x7f7fffff);
            Write(samplerOffset + 48, 5);

            if (!HasPointClampSampler(Wrap(), 0, 0, 5) || HasPointClampSampler(Wrap(), 0, 0, 1))
            {
                throw new InvalidOperationException("Point/clamp sampler visibility contract failed.");
            }

            Write(samplerOffset + 4, 1);

            if (HasPointClampSampler(Wrap(), 0, 0, 5))
            {
                throw new InvalidOperationException("Wrap sampler mistaken for point/clamp sampler.");
            }

            continue;

            void Write(int at, uint value)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(root.AsSpan(at), value);
            }

            //Loc Func Wrap
            byte[] Wrap()
            {
                var blob = new byte[44 + root.Length];
                "DXBC"u8.CopyTo(blob);
                "RTS0"u8.CopyTo(blob.AsSpan(36));
                BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(24), (uint)blob.Length);
                BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(28), 1);
                BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(32), 36);
                BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(40), (uint)root.Length);
                root.CopyTo(blob, 44);

                return blob;
            }
        }

        Console.WriteLine(
            "[graphics-probe] Versioned root table resolution, register spaces, offsets and bounds passed (CPU only).");
    }
}
