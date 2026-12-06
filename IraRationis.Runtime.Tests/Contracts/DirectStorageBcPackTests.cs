// /*
//  * @file DirectStorageBcPackTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Contracts\DirectStorageBcPackTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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

using System.IO.Compression;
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
            s: "5050505050505050030303030303030380801020101020104040000401010401"
            + "0000200000000000414100050202050250505050030303038080808000004000"
            + "0406000200004100");

        Span<byte> block = stackalloc byte[8];
        ReadOnlySpan<byte> expected = [0x00, 0x08, 0x00, 0x00, 0x50, 0x50, 0xfa, 0xfa];

        Require(
            condition: BcPackBc1Decoder.TryDecode(
                source: packed,
                destination: block)
            && block.SequenceEqual(other: expected),
            message: "Authored BC1 endpoints and quadrant indices");

        Require(
            condition: !BcPackBc1Decoder.TryDecode(
                source: packed.AsSpan(
                    start: 0,
                    length: packed.Length - 1),
                destination: block),
            message: "Truncated BC1 input is refused");

        Require(
            condition: !BcPackBc1Decoder.TryDecode(
                source: packed,
                destination: block[..^1]),
            message: "Partial BC1 destination block is refused");

        Require(
            condition: !BcPackBc1Decoder.TryDecode(
                source: [.. packed, 0xff],
                destination: block),
            message: "BC1 input with trailing data is refused");

        Require(
            condition: !BcPackBc1Decoder.TryDecode(
                source: packed,
                destination: block[..^1],
                dictionary: null,
                failure: out var failure,
                failedBlock: out var failedBlock)
            && failure == "invalid-length"
            && failedBlock == -1,
            message: "BC1 rejection identifies invalid lengths");

        Require(
            condition: BcPackBc1Decoder.TryDecode(
                source: packed,
                destination: block,
                dictionary: null,
                failure: out failure,
                failedBlock: out failedBlock)
            && failure == "none"
            && failedBlock == -1
            && block.SequenceEqual(other: expected),
            message: "BC1 evidence path preserves valid decoding");

        // The second block predicts its endpoints from the first. Some lanes need a refill byte.
        var packedPair = Convert.FromHexString(
            s: "d0d0d0d0d0d0d0d00304030303030303040410401010401000010002000002"
            + "000400840814140814110201040202040205d0d0d0d0030303030404040400"
            + "0000000404040409090909");

        Span<byte> blockPair = stackalloc byte[16];

        ReadOnlySpan<byte> expectedPair =
        [
            0x00, 0x08, 0x00, 0x00, 0xaa, 0xaa, 0xaa, 0xaa,
            0x00, 0x08, 0x00, 0x00, 0xff, 0xff, 0xff, 0xff
        ];

        Require(
            condition: BcPackBc1Decoder.TryDecode(
                source: packedPair,
                destination: blockPair)
            && blockPair.SequenceEqual(other: expectedPair),
            message: "BC1 refills and prior-block prediction");

        var dictionaryReference = Convert.FromHexString(
            s: "5050505050505050030303030303030380801020101020100040000401010401"
            + "0400200000000000004100050202050250505050030303038080808000004000"
            + "0406000200004100");

        Require(
            condition: !BcPackBc1Decoder.TryDecode(
                source: dictionaryReference,
                destination: block),
            message: "BC1 preset references require a known dictionary entry");

        var history = new uint?[255];
        var quadrants = new byte?[256];

        history[0] = 0;

        Require(
            condition: BcPackBc1Dictionary.TryCreate(
                endpointHistory: history,
                quadrantCodes: quadrants,
                dictionary: out var dictionary)
            && BcPackBc1Decoder.TryDecode(
                source: dictionaryReference,
                destination: block,
                dictionary: dictionary)
            && block.SequenceEqual(other: expected),
            message: "BC1 uses the supplied first preset entry");

        quadrants[4] = 0;

        Require(
            condition: !BcPackBc1Dictionary.TryCreate(
                endpointHistory: history,
                quadrantCodes: quadrants,
                dictionary: out var _),
            message: "An additional quadrant cannot duplicate the exact uniform selector");

        var entropyState = 0x0100_0001U;

        Require(
            condition: BcPackEntropyModel.Decode(
                state: ref entropyState,
                model: 12,
                width: 5)
            == 0
            && entropyState == 53_290U * 256,
            message: "Nonuniform entropy model uses the exact integer frequency");

        VerifyStoragePublication(
            packed: packed,
            expected: expected);

        VerifyRgtcAssembly();
        BcPackExactDecoder.Verify();
        VerifyZlibAtomicPublication();

        Console.WriteLine(value: "[dstorage-probe] Authored BC1 block and malformed-input checks passed.");
    }

    private static void VerifyRgtcAssembly()
    {
        var pairs = new byte[64];

        for (var i = 0; i < pairs.Length; i++)
        {
            pairs[i] = (byte)i;
        }

        Require(
            condition: BcPackRgtcTables.TryCreate(
                pairs: pairs,
                presets: new uint?[256],
                tables: out var tables)
            && tables != null,
            message: "Authored RGTC codebook");

        Span<byte> even = stackalloc byte[12];
        Span<byte> odd = stackalloc byte[12];
        Span<byte> output = stackalloc byte[32];
        even.Clear();
        odd.Clear();
        output.Clear();
        even[index: 2] = 2;
        odd[index: 2] = 1;
        even[index: 3] = 4;
        odd[index: 3] = 3;
        even[index: 4] = 1;
        odd[index: 4] = 2;

        Require(
            condition: BcPackRgtcDecoder.TryAssemble(
                channels: 2,
                even: even,
                odd: odd,
                output: output,
                offset: 0,
                tables: tables!)
            && output[index: 0] == 129
            && output[index: 1] == 127
            && output[index: 2] == 129
            && output[index: 8] == 130
            && output[index: 9] == 126,
            message: "BC5 endpoint and row-pair reconstruction");

        even[index: 0] = 1;
        odd[index: 0] = 0;

        Require(
            condition: !BcPackRgtcDecoder.TryAssemble(
                channels: 2,
                even: even,
                odd: odd,
                output: output,
                offset: 0,
                tables: tables!),
            message: "Missing preset is rejected rather than fabricated");

        even.Clear();
        even[index: 2] = 2;
        even[index: 3] = 1;
        even[index: 4] = 63;

        Require(
            condition: BcPackRgtcDecoder.TryAssemble(
                channels: 1,
                even: even,
                odd: odd,
                output: output,
                offset: 0,
                tables: tables!)
            && output[index: 0] == 129
            && output[index: 1] == 127
            && output[index: 2] == 63,
            message: "BC4 endpoint and selector reconstruction");

        pairs[0] = pairs[1];

        Require(
            condition: !BcPackRgtcTables.TryCreate(
                pairs: pairs,
                presets: new uint?[256],
                tables: out var _),
            message: "Duplicate RGTC code rejected");

        Console.WriteLine(value: "[dstorage-probe] R25 BC4/BC5 authored block contracts passed (no title codebooks).");
    }

    private static unsafe void VerifyZlibAtomicPublication()
    {
        using var compressed = new MemoryStream();

        using (var stream = new ZLibStream(
                   stream: compressed,
                   compressionLevel: CompressionLevel.Fastest,
                   leaveOpen: true))
        {
            stream.Write(buffer: new byte[] { 1, 2, 3, 4, 5 });
        }

        var packed = compressed.ToArray();
        Span<byte> output = stackalloc byte[5];
        output.Fill(value: 0xA5);

        fixed (byte* source = packed)
        {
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

                Require(
                    condition: DirectStorageModule.Execute(
                        request: request,
                        file: 0,
                        bytesWritten: out var written)
                    < 0
                    && written == 0
                    && output.IndexOfAnyExcept(value: (byte)0xA5) == -1,
                    message: "Oversized zlib stream publishes nothing");

                request.DestinationSize = 5;

                Require(
                    condition: DirectStorageModule.Execute(
                        request: request,
                        file: 0,
                        bytesWritten: out written)
                    == 0
                    && written == 5
                    && output.SequenceEqual(other: new byte[] { 1, 2, 3, 4, 5 }),
                    message: "Valid zlib stream publishes exact bytes");
            }
        }
    }

    private static unsafe void VerifyStoragePublication(
        byte[] packed,
        ReadOnlySpan<byte> expected)
    {
        Span<byte> destination = stackalloc byte[expected.Length];

        fixed (byte* source = packed)
        {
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

                Require(
                    condition: DirectStorageModule.Execute(
                        request: request,
                        file: 0,
                        bytesWritten: out var written)
                    == 0
                    && written == expected.Length
                    && destination.SequenceEqual(other: expected),
                    message: "BC1 bytes reach the caller through DirectStorage");

                destination.Fill(value: 0xA5);
                request.SourceSize--;

                Require(
                    condition: DirectStorageModule.Execute(
                        request: request,
                        file: 0,
                        bytesWritten: out written)
                    < 0
                    && written == 0
                    && destination.IndexOfAnyExcept(value: (byte)0xA5) == -1,
                    message: "Failed BC1 request leaves the caller's destination untouched");
            }
        }
    }

    private static void Require(
        bool condition,
        string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: $"DirectStorage BCPack contract failed. {message}.");
        }
    }
}
