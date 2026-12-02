/*
 * @file        DirectStorageBcPackTests.cs
 * @description Verifies BC1 decoding and publication with authored byte fixtures.
 * @author      Damon William
 * @date        2026-11-27
 *
 * @details     The fixtures cover exact blocks, malformed inputs, dictionary lookups, and unchanged output after rejection.
 *
 * See the repository license and attribution notices.
 */

using IraRationis.HLE.Storage;
using IraRationis.HLE.Storage.BcPack;
using IraRationis.HLE.Storage.Models;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class DirectStorageBcPackTests
{
    internal static void Run()
    {
        // Authored from the uniform rANS model and the eight-byte feeder. The twelve lanes encode a
        // red endpoint residual and four different uniform quadrants, with no preset dictionary references.
        var packed = Convert.FromHexString(
            "5050505050505050030303030303030380801020101020104040000401010401" +
            "0000200000000000414100050202050250505050030303038080808000004000" +
            "0406000200004100");
        Span<byte> block = stackalloc byte[8];
        ReadOnlySpan<byte> expected = [0x00, 0x08, 0x00, 0x00, 0x50, 0x50, 0xfa, 0xfa];

        Require(BcPackBc1Decoder.TryDecode(packed, block) && block.SequenceEqual(expected),
            "Authored BC1 endpoints and quadrant indices");
        Require(!BcPackBc1Decoder.TryDecode(packed.AsSpan(0, packed.Length - 1), block),
            "Truncated BC1 input is refused");
        Require(!BcPackBc1Decoder.TryDecode(packed, block[..^1]), "Partial BC1 destination block is refused");
        Require(!BcPackBc1Decoder.TryDecode([.. packed, 0xff], block), "BC1 input with trailing data is refused");

        Require(!BcPackBc1Decoder.TryDecode(packed, block[..^1], null, out var failure, out var failedBlock) &&
                failure == "invalid-length" && failedBlock == -1, "BC1 rejection identifies invalid lengths");
        Require(BcPackBc1Decoder.TryDecode(packed, block, null, out failure, out failedBlock) &&
                failure == "none" && failedBlock == -1 && block.SequenceEqual(expected),
            "BC1 evidence path preserves valid decoding");

        // The second block predicts its endpoints from the first. Some lanes need a refill byte.
        var packedPair = Convert.FromHexString(
            "d0d0d0d0d0d0d0d00304030303030303040410401010401000010002000002" +
            "000400840814140814110201040202040205d0d0d0d0030303030404040400" +
            "0000000404040409090909");
        Span<byte> blockPair = stackalloc byte[16];
        ReadOnlySpan<byte> expectedPair =
        [
            0x00, 0x08, 0x00, 0x00, 0xaa, 0xaa, 0xaa, 0xaa,
            0x00, 0x08, 0x00, 0x00, 0xff, 0xff, 0xff, 0xff
        ];

        Require(BcPackBc1Decoder.TryDecode(packedPair, blockPair) && blockPair.SequenceEqual(expectedPair),
            "BC1 refills and prior-block prediction");

        var dictionaryReference = Convert.FromHexString(
            "5050505050505050030303030303030380801020101020100040000401010401" +
            "0400200000000000004100050202050250505050030303038080808000004000" +
            "0406000200004100");

        Require(!BcPackBc1Decoder.TryDecode(dictionaryReference, block),
            "BC1 preset references require a known dictionary entry");

        var history = new uint?[255];
        var quadrants = new byte?[256];

        history[0] = 0;

        Require(BcPackBc1Dictionary.TryCreate(history, quadrants, out var dictionary) &&
                BcPackBc1Decoder.TryDecode(dictionaryReference, block, dictionary) && block.SequenceEqual(expected),
            "BC1 uses the supplied first preset entry");

        quadrants[4] = 0;

        Require(!BcPackBc1Dictionary.TryCreate(history, quadrants, out _),
            "An additional quadrant cannot duplicate the exact uniform selector");

        var entropyState = 0x0100_0001U;

        Require(BcPackEntropyModel.Decode(ref entropyState, model: 12, width: 5) == 0 &&
                entropyState == 53_290U * 256,
            "Nonuniform entropy model uses the exact integer frequency");

        VerifyStoragePublication(packed, expected);
        VerifyRgtcAssembly();
        BcPackExactDecoder.Verify();
        VerifyZlibAtomicPublication();

        Console.WriteLine("[dstorage-probe] Authored BC1 block and malformed-input checks passed.");
    }

    private static void VerifyRgtcAssembly()
    {
        var pairs = new byte[64];
        for (var i = 0; i < pairs.Length; i++)
        {
            pairs[i] = (byte)i;
        }

        Require(BcPackRgtcTables.TryCreate(pairs, new uint?[256], out var tables) && tables != null,
            "Authored RGTC codebook");
        Span<byte> even = stackalloc byte[12];
        Span<byte> odd = stackalloc byte[12];
        Span<byte> output = stackalloc byte[32];
        even.Clear();
        odd.Clear();
        output.Clear();
        even[2] = 2;
        odd[2] = 1;
        even[3] = 4;
        odd[3] = 3;
        even[4] = 1;
        odd[4] = 2;
        Require(BcPackRgtcDecoder.TryAssemble(2, even, odd, output, 0, tables!) &&
                output[0] == 129 && output[1] == 127 && output[2] == 129 &&
                output[8] == 130 && output[9] == 126, "BC5 endpoint and row-pair reconstruction");
        even[0] = 1;
        odd[0] = 0;
        Require(!BcPackRgtcDecoder.TryAssemble(2, even, odd, output, 0, tables!),
            "Missing preset is rejected rather than fabricated");
        even.Clear();
        even[2] = 2;
        even[3] = 1;
        even[4] = 63;
        Require(BcPackRgtcDecoder.TryAssemble(1, even, odd, output, 0, tables!) &&
                output[0] == 129 && output[1] == 127 && output[2] == 63,
            "BC4 endpoint and selector reconstruction");
        pairs[0] = pairs[1];
        Require(!BcPackRgtcTables.TryCreate(pairs, new uint?[256], out _), "Duplicate RGTC code rejected");
        Console.WriteLine("[dstorage-probe] R25 BC4/BC5 authored block contracts passed (no title codebooks).");
    }

    private static unsafe void VerifyZlibAtomicPublication()
    {
        using var compressed = new MemoryStream();
        using (var stream = new System.IO.Compression.ZLibStream(compressed,
                   System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        {
            stream.Write(new byte[] { 1, 2, 3, 4, 5 });
        }

        var packed = compressed.ToArray();
        Span<byte> output = stackalloc byte[5];
        output.Fill(0xA5);
        fixed (byte* source = packed)
        fixed (byte* destination = output)
        {
            var request = new StorageRequest
            {
                Options = (1UL << 22) | 1,
                Source = (nint)source,
                SourceSize = (uint)packed.Length,
                Destination = (nint)destination,
                DestinationSize = 4
            };
            Require(DirectStorageModule.Execute(request, 0, out var written) < 0 && written == 0 &&
                    output.IndexOfAnyExcept((byte)0xA5) == -1, "Oversized zlib stream publishes nothing");
            request.DestinationSize = 5;
            Require(DirectStorageModule.Execute(request, 0, out written) == 0 && written == 5 &&
                    output.SequenceEqual(new byte[] { 1, 2, 3, 4, 5 }), "Valid zlib stream publishes exact bytes");
        }
    }

    private static unsafe void VerifyStoragePublication(byte[] packed, ReadOnlySpan<byte> expected)
    {
        Span<byte> destination = stackalloc byte[expected.Length];

        fixed (byte* source = packed)
        fixed (byte* output = destination)
        {
            var request = new StorageRequest
            {
                Options = (1UL << 22) | 2,
                Source = (nint)source,
                SourceSize = (uint)packed.Length,
                Destination = (nint)output,
                DestinationSize = (uint)destination.Length
            };

            Require(DirectStorageModule.Execute(request, 0, out var written) == 0 &&
                    written == expected.Length && destination.SequenceEqual(expected),
                "BC1 bytes reach the caller through DirectStorage");

            destination.Fill(0xA5);
            request.SourceSize--;

            Require(DirectStorageModule.Execute(request, 0, out written) < 0 &&
                    written == 0 && destination.IndexOfAnyExcept((byte)0xA5) == -1,
                "Failed BC1 request leaves the caller's destination untouched");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"DirectStorage BCPack contract failed. {message}.");
        }
    }
}
