/*
 * @file SparseColorOutputLayoutTests.cs
 * @description Verifies exact sparse color slot selection and malformed record rejection.
 * @author Damon William
 * @date 2026-11-29
 */

using System.Buffers.Binary;
using IraRationis.Shaders.Raster;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class SparseColorOutputLayoutTests
{
    internal static void Run()
    {
        const int signatureStart = 8;
        const int signatureEntryBytes = 32;
        const int semanticNameOffset = signatureStart + 2 * signatureEntryBytes;
        const int thirdTargetMaskOffset = 0x80;
        const byte allChannels = 0xF;
        const byte firstAndThirdSlots = 0b0000_0101;
        var signature = new byte[semanticNameOffset + "SV_Target\0"u8.Length];
        var blend = new byte[336];
        var formats = new byte[40];

        Write(signature, 0, 2);
        Write(signature, 4, signatureStart);
        "SV_Target\0"u8.CopyTo(signature.AsSpan(semanticNameOffset));
        WriteTarget(signature.AsSpan(signatureStart), semanticNameOffset, 0);
        WriteTarget(signature.AsSpan(signatureStart + signatureEntryBytes), semanticNameOffset, 2);
        Write(blend, 0, 8);
        Write(blend, 8, 1);
        blend[0x30] = allChannels;
        blend[thirdTargetMaskOffset] = allChannels;
        Write(formats, 0, 15);
        Write(formats, 4, 29);
        Write(formats, 12, 28);
        Write(formats, 36, 5);

        if (!SparseColorOutputLayout.TryRead(signature, blend, formats, out var layout) ||
            layout != new SparseColorOutputLayout(5, firstAndThirdSlots, firstAndThirdSlots))
        {
            throw new InvalidOperationException("Sparse output layout changed the location of a written target.");
        }

        blend[0x58] = allChannels;
        Write(formats, 8, 28);

        if (SparseColorOutputLayout.TryRead(signature, blend, formats, out _))
        {
            throw new InvalidOperationException("Sparse output layout accepted a write to an undeclared target.");
        }

        blend[0x58] = 0;
        WriteTarget(signature.AsSpan(signatureStart + signatureEntryBytes), semanticNameOffset, 0);

        if (SparseColorOutputLayout.TryRead(signature, blend, formats, out _) ||
            SparseColorOutputLayout.TryRead(signature.AsSpan(0, semanticNameOffset), blend, formats, out _))
        {
            throw new InvalidOperationException("Sparse output layout accepted duplicate or truncated outputs.");
        }

        Console.WriteLine("Sparse MRT shader signature and target write-mask contracts passed (CPU only).");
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
