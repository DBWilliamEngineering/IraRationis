// /*
//  * @file SparseColorOutputLayoutTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Contracts\SparseColorOutputLayoutTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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
        (var signature, var blend, var formats) = CreateDecorationLayout(targets: firstAndThirdSlots);

        blend[secondTargetMaskOffset] = AllChannels;

        if (SparseColorOutputLayout.TryRead(
                signature: signature,
                blend: blend,
                formats: formats,
                layout: out var _))
        {
            throw new InvalidOperationException(
                message: "Sparse output layout accepted a write to an undeclared target.");
        }

        blend[secondTargetMaskOffset] = 0;
        blend[FirstTargetMaskOffset + 2 * BlendTargetBytes] = 0;

        if (!SparseColorOutputLayout.TryRead(
                signature: signature,
                blend: blend,
                formats: formats,
                layout: out var maskedLayout)
            || maskedLayout
            != new SparseColorOutputLayout(
                BoundSlots: BoundDecorationTargets,
                ShaderOutputs: firstAndThirdSlots,
                WritableOutputs: PrimaryTargetMask))
        {
            throw new InvalidOperationException(
                message: "Sparse output layout lost the distinction between shader and PSO masks.");
        }

        blend[FirstTargetMaskOffset + 2 * BlendTargetBytes] = AllChannels;

        WriteTarget(
            entry: signature.AsSpan(start: SignatureStart + SignatureEntryBytes),
            name: semanticNameOffset,
            target: 0);

        if (SparseColorOutputLayout.TryRead(
                signature: signature,
                blend: blend,
                formats: formats,
                layout: out var _)
            || SparseColorOutputLayout.TryRead(
                signature: signature.AsSpan(
                    start: 0,
                    length: semanticNameOffset),
                blend: blend,
                formats: formats,
                layout: out var _))
        {
            throw new InvalidOperationException(
                message: "Sparse output layout accepted duplicate or truncated outputs.");
        }

        Console.WriteLine(value: "Sparse MRT shader signature and target write-mask contracts passed (CPU only).");
    }

    private static void VerifyDecorationVariants()
    {
        const int optionalTargets = BoundDecorationTargets - 1;
        const int variants = 1 << optionalTargets;

        for (var variant = 0; variant < variants; variant++)
        {
            var targets = (byte)((variant << 1) | PrimaryTargetMask);
            (var signature, var blend, var formats) = CreateDecorationLayout(targets: targets);

            if (!SparseColorOutputLayout.TryRead(
                    signature: signature,
                    blend: blend,
                    formats: formats,
                    layout: out var layout,
                    requireFullWrites: true)
                || layout
                != new SparseColorOutputLayout(
                    BoundSlots: BoundDecorationTargets,
                    ShaderOutputs: targets,
                    WritableOutputs: targets))
            {
                throw new InvalidOperationException(
                    message: $"Decoration output mask 0x{targets:X2} did not preserve its slots.");
            }

            const byte redOnly = 0x1;
            blend[FirstTargetMaskOffset] = redOnly;

            if (SparseColorOutputLayout.TryRead(
                    signature: signature,
                    blend: blend,
                    formats: formats,
                    layout: out var _,
                    requireFullWrites: true)
                || !SparseColorOutputLayout.TryRead(
                    signature: signature,
                    blend: blend,
                    formats: formats,
                    layout: out layout)
                || layout.WritableOutputs != targets)
            {
                throw new InvalidOperationException(
                    message: $"Decoration output mask 0x{targets:X2} failed its full-color write contract.");
            }
        }
    }

    private static (byte[] Signature, byte[] Blend, byte[] Formats) CreateDecorationLayout(
        byte targets)
    {
        const int independentBlendOffset = 2 * sizeof(uint);
        var outputCount = BitOperations.PopCount(value: targets);
        var nameOffset = SignatureStart + outputCount * SignatureEntryBytes;
        var targetName = "SV_Target\0"u8;
        var signature = new byte[nameOffset + targetName.Length];
        var blend = new byte[BlendRecordBytes];
        var formats = new byte[FormatRecordBytes];

        Write(
            data: signature,
            offset: 0,
            value: (uint)outputCount);

        Write(
            data: signature,
            offset: sizeof(uint),
            value: SignatureStart);

        targetName.CopyTo(destination: signature.AsSpan(start: nameOffset));

        Write(
            data: blend,
            offset: 0,
            value: BlendRecordKind);

        Write(
            data: blend,
            offset: independentBlendOffset,
            value: 1);

        Write(
            data: formats,
            offset: 0,
            value: FormatRecordKind);

        Write(
            data: formats,
            offset: FormatCountOffset,
            value: BoundDecorationTargets);

        var entryOffset = SignatureStart;

        for (var slot = 0; slot < BoundDecorationTargets; slot++)
        {
            Write(
                data: formats,
                offset: (slot + 1) * sizeof(uint),
                value: slot == 0
                    ? PrimaryColorFormat
                    : SecondaryColorFormat);

            if ((targets & (1 << slot)) == 0)
            {
                continue;
            }

            WriteTarget(
                entry: signature.AsSpan(start: entryOffset),
                name: (uint)nameOffset,
                target: (uint)slot);

            blend[FirstTargetMaskOffset + slot * BlendTargetBytes] = AllChannels;
            entryOffset += SignatureEntryBytes;
        }

        return (signature, blend, formats);
    }

    private static void WriteTarget(
        Span<byte> entry,
        uint name,
        uint target)
    {
        Write(
            data: entry,
            offset: 4,
            value: name);

        Write(
            data: entry,
            offset: 8,
            value: target);

        Write(
            data: entry,
            offset: 12,
            value: 64);

        Write(
            data: entry,
            offset: 16,
            value: 3);

        Write(
            data: entry,
            offset: 20,
            value: target);

        entry[index: 24] = 0xF;
    }

    private static void Write(
        Span<byte> data,
        int offset,
        uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: data[offset..],
            value: value);
    }
}
