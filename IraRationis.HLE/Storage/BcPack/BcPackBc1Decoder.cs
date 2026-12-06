// /*
//  * @file BcPackBc1Decoder.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Storage\BcPack\BcPackBc1Decoder.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file        BcPackBc1Decoder.cs
 * @description Reconstructs BC1 blocks from validated BCPack symbol streams.
 * @author      Damon William
 * @date        2026-11-27
 *
 * @details     The caller supplies staging storage and publishes it only after the complete stream is validated.
 *
 * See the repository license and attribution notices.
 */

using System.Buffers.Binary;

namespace IraRationis.HLE.Storage.BcPack;

internal static class BcPackBc1Decoder
{
    private const int BlockBytes = 8;

    private const int EndpointBytes = 4;

    private const int LaneCount = 12;

    // Destination is staging storage. Publish it only after the stream closes successfully.
    internal static bool TryDecode(
        ReadOnlySpan<byte> source,
        Span<byte> destination,
        BcPackBc1Dictionary? dictionary = null)
    {
        return TryDecode(
            source: source,
            destination: destination,
            dictionary: dictionary,
            failure: out var _,
            failedBlock: out var _);
    }

    internal static bool TryDecode(
        ReadOnlySpan<byte> source,
        Span<byte> destination,
        BcPackBc1Dictionary? dictionary,
        out string failure,
        out int failedBlock)
    {
        failure = "none";
        failedBlock = -1;

        if (source.IsEmpty || destination.IsEmpty || destination.Length % BlockBytes != 0)
        {
            failure = "invalid-length";

            return false;
        }

        dictionary ??= BcPackBc1Dictionary.Empty;

        ReadOnlySpan<byte> widths = [8, 8, 5, 6, 5, 5, 6, 5, 8, 8, 8, 8];

        var blockCount = destination.Length / BlockBytes;

        Span<BcPackEntropyLane> lanes = stackalloc BcPackEntropyLane[LaneCount];
        Span<byte> symbols = stackalloc byte[LaneCount];

        var reader = new BcPackEntropyReader(
            source: source,
            lanes: lanes,
            widths: widths,
            expectedUnits: blockCount);

        for (var block = 0; block < blockCount; block++)
        {
            if (!reader.TryReadUnit(symbols: symbols))
            {
                failure = "entropy-unit";
                failedBlock = block;

                return false;
            }

            if (!TryReconstructBlock(
                    symbols: symbols,
                    destination: destination,
                    block: block,
                    dictionary: dictionary))
            {
                failure = "block-reconstruction";
                failedBlock = block;

                return false;
            }
        }

        if (!reader.TryFinish())
        {
            failure = "entropy-finish";
            failedBlock = blockCount;

            return false;
        }

        return true;
    }

    private static bool TryReconstructBlock(
        ReadOnlySpan<byte> symbols,
        Span<byte> destination,
        int block,
        BcPackBc1Dictionary dictionary)
    {
        if (!TryResolvePredictor(
                symbol: symbols[index: 0],
                destination: destination,
                block: block,
                dictionary: dictionary,
                predictor: out var predictor)
            || !TryResolveSelectors(
                symbols: symbols,
                dictionary: dictionary,
                selectors: out var selectors))
        {
            return false;
        }

        var output = destination.Slice(
            start: block * BlockBytes,
            length: BlockBytes);

        var first = ApplyResiduals(
            endpoint: (ushort)predictor,
            symbols: symbols[2..5]);

        var second = ApplyResiduals(
            endpoint: (ushort)(predictor >> 16),
            symbols: symbols[5..8]);

        BinaryPrimitives.WriteUInt16LittleEndian(
            destination: output,
            value: first);

        BinaryPrimitives.WriteUInt16LittleEndian(
            destination: output[2..],
            value: second);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: output[EndpointBytes..],
            value: selectors);

        return true;
    }

    private static bool TryResolvePredictor(
        byte symbol,
        ReadOnlySpan<byte> destination,
        int block,
        BcPackBc1Dictionary dictionary,
        out uint predictor)
    {
        predictor = 0;

        if (symbol == 0)
        {
            return true;
        }

        var distance = (symbol & 1) == 0
            ? symbol >> 1
            : byte.MaxValue - (symbol >> 1);

        if (distance > block)
        {
            return dictionary.TryGetEndpointPair(
                distanceBeforeStart: distance - block,
                endpoints: out predictor);
        }

        predictor = BinaryPrimitives.ReadUInt32LittleEndian(source: destination[((block - distance) * BlockBytes)..]);

        return true;
    }

    private static bool TryResolveSelectors(
        ReadOnlySpan<byte> symbols,
        BcPackBc1Dictionary dictionary,
        out uint selectors)
    {
        selectors = 0;

        if (symbols[index: 1] != 0
            || !dictionary.TryGetQuadrantCode(
                selector: symbols[index: 8],
                code: out var topLeft)
            || !dictionary.TryGetQuadrantCode(
                selector: symbols[index: 9],
                code: out var topRight)
            || !dictionary.TryGetQuadrantCode(
                selector: symbols[index: 10],
                code: out var bottomLeft)
            || !dictionary.TryGetQuadrantCode(
                selector: symbols[index: 11],
                code: out var bottomRight))
        {
            return false;
        }

        selectors = InterleaveRows(
                left: topLeft,
                right: topRight)
            | ((uint)InterleaveRows(
                    left: bottomLeft,
                    right: bottomRight)
                << 16);

        return true;
    }

    private static ushort InterleaveRows(
        byte left,
        byte right)
    {
        return (ushort)((left & 0x0f) | ((right & 0x0f) << 4) | ((left & 0xf0) << 4) | ((right & 0xf0) << 8));
    }

    private static ushort ApplyResiduals(
        ushort endpoint,
        ReadOnlySpan<byte> symbols)
    {
        var red = ((endpoint >> 11) + DecodeResidual(symbol: symbols[index: 0])) & 31;
        var green = (((endpoint >> 5) & 63) + DecodeResidual(symbol: symbols[index: 1])) & 63;
        var blue = ((endpoint & 31) + DecodeResidual(symbol: symbols[index: 2])) & 31;

        return (ushort)((red << 11) | (green << 5) | blue);
    }

    private static int DecodeResidual(
        byte symbol)
    {
        return (symbol >> 1) ^ -(symbol & 1);
    }
}
