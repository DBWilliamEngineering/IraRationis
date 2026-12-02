/*
 * @file SparseColorOutputLayoutTests.cs
 * @description Verifies exact sparse color slot selection and malformed record rejection.
 * @author Damon William
 * @date 2026-11-29
 */

using System.Buffers.Binary;
using System.Numerics;
using IraRationis.Shaders.Raster;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class SparseColorOutputLayoutTests
{
    private const int SignatureStart = 8;
    private const int SignatureEntryBytes = 32;
    private const int BlendRecordBytes = 336;
    private const int FormatRecordBytes = 40;
    private const int BlendTargetBytes = 40;
    private const int FirstTargetMaskOffset = 0x30;
    private const int FormatCountOffset = FormatRecordBytes - sizeof(uint);
    private const int BoundDecorationTargets = 5;
    private const uint BlendRecordKind = 8;
    private const uint FormatRecordKind = 15;
    private const uint PrimaryColorFormat = 29;
    private const uint SecondaryColorFormat = 28;
    private const byte AllChannels = 0xF;
    private const byte PrimaryTargetMask = 1;

    internal static void Run()
    {
        VerifyDecorationVariants();

        const int secondTargetMaskOffset = FirstTargetMaskOffset + BlendTargetBytes;
        const int semanticNameOffset = SignatureStart + 2 * SignatureEntryBytes;
        const byte firstAndThirdSlots = 0b0000_0101;
        var (signature, blend, formats) = CreateDecorationLayout(firstAndThirdSlots);

        blend[secondTargetMaskOffset] = AllChannels;

        if (SparseColorOutputLayout.TryRead(signature, blend, formats, out _))
        {
            throw new InvalidOperationException("Sparse output layout accepted a write to an undeclared target.");
        }

        blend[secondTargetMaskOffset] = 0;
        blend[FirstTargetMaskOffset + 2 * BlendTargetBytes] = 0;

        if (!SparseColorOutputLayout.TryRead(signature, blend, formats, out var maskedLayout) ||
            maskedLayout != new SparseColorOutputLayout(BoundDecorationTargets, firstAndThirdSlots, PrimaryTargetMask))
        {
            throw new InvalidOperationException(
                "Sparse output layout lost the distinction between shader and PSO masks.");
        }

        blend[FirstTargetMaskOffset + 2 * BlendTargetBytes] = AllChannels;
        WriteTarget(signature.AsSpan(SignatureStart + SignatureEntryBytes), semanticNameOffset, 0);

        if (SparseColorOutputLayout.TryRead(signature, blend, formats, out _) ||
            SparseColorOutputLayout.TryRead(signature.AsSpan(0, semanticNameOffset), blend, formats, out _))
        {
            throw new InvalidOperationException("Sparse output layout accepted duplicate or truncated outputs.");
        }

        Console.WriteLine("Sparse MRT shader signature and target write-mask contracts passed (CPU only).");
    }

    private static void VerifyDecorationVariants()
    {
        const int optionalTargets = BoundDecorationTargets - 1;
        const int variants = 1 << optionalTargets;

        for (var variant = 0; variant < variants; variant++)
        {
            var targets = (byte)((variant << 1) | PrimaryTargetMask);
            var (signature, blend, formats) = CreateDecorationLayout(targets);

            if (!SparseColorOutputLayout.TryRead(signature, blend, formats, out var layout, requireFullWrites: true) ||
                layout != new SparseColorOutputLayout(BoundDecorationTargets, targets, targets))
            {
                throw new InvalidOperationException(
                    $"Decoration output mask 0x{targets:X2} did not preserve its slots.");
            }

            const byte redOnly = 0x1;
            blend[FirstTargetMaskOffset] = redOnly;

            if (SparseColorOutputLayout.TryRead(signature, blend, formats, out _, requireFullWrites: true) ||
                !SparseColorOutputLayout.TryRead(signature, blend, formats, out layout) ||
                layout.WritableOutputs != targets)
            {
                throw new InvalidOperationException(
                    $"Decoration output mask 0x{targets:X2} failed its full-color write contract.");
            }
        }
    }

    private static (byte[] Signature, byte[] Blend, byte[] Formats) CreateDecorationLayout(byte targets)
    {
        const int independentBlendOffset = 2 * sizeof(uint);
        var outputCount = BitOperations.PopCount(targets);
        var nameOffset = SignatureStart + outputCount * SignatureEntryBytes;
        var targetName = "SV_Target\0"u8;
        var signature = new byte[nameOffset + targetName.Length];
        var blend = new byte[BlendRecordBytes];
        var formats = new byte[FormatRecordBytes];

        Write(signature, 0, (uint)outputCount);
        Write(signature, sizeof(uint), SignatureStart);
        targetName.CopyTo(signature.AsSpan(nameOffset));
        Write(blend, 0, BlendRecordKind);
        Write(blend, independentBlendOffset, 1);
        Write(formats, 0, FormatRecordKind);
        Write(formats, FormatCountOffset, BoundDecorationTargets);

        var entryOffset = SignatureStart;

        for (var slot = 0; slot < BoundDecorationTargets; slot++)
        {
            Write(formats, (slot + 1) * sizeof(uint), slot == 0 ? PrimaryColorFormat : SecondaryColorFormat);

            if ((targets & (1 << slot)) == 0)
            {
                continue;
            }

            WriteTarget(signature.AsSpan(entryOffset), (uint)nameOffset, (uint)slot);
            blend[FirstTargetMaskOffset + slot * BlendTargetBytes] = AllChannels;
            entryOffset += SignatureEntryBytes;
        }

        return (signature, blend, formats);
    }

    private static void WriteTarget(Span<byte> entry, uint name, uint target)
    {
        Write(entry, 4, name);
        Write(entry, 8, target);
        Write(entry, 12, 64);
        Write(entry, 16, 3);
        Write(entry, 20, target);
        entry[24] = 0xF;
    }

    private static void Write(Span<byte> data, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(data[offset..], value);
    }
}
