// /*
//  * @file BcPackExactDecoder.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Storage\BcPack\BcPackExactDecoder.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;

namespace IraRationis.HLE.Storage.BcPack;

internal static class BcPackExactDecoder
{
    internal static bool Supports(
        ulong mode)
    {
        return mode is 2 or 6 or 8 or 10 or 12 or 14;
    }

    internal static int BlockBytes(
        ulong mode)
    {
        return mode is 2 or 8
            ? 8
            : 16;
    }

    internal static bool TryDecode(
        ulong mode,
        ReadOnlySpan<byte> compressed,
        Span<byte> destination,
        BcPackExactTables tables,
        out string failure,
        out int failedBlock)
    {
        failure = "invalid-length";
        failedBlock = -1;
        var stride = BlockBytes(mode: mode);

        if (!Supports(mode: mode) || compressed.IsEmpty || destination.IsEmpty || destination.Length % stride != 0)
        {
            return false;
        }

        var format = (int)(mode / 2);

        ReadOnlySpan<byte> widths = format switch
        {
            1 => [8, 8, 5, 6, 5, 5, 6, 5, 8, 8, 8, 8],
            3 => [4, 4, 8, 6, 6, 6, 6, 5, 6, 5, 8, 8],
            4 => [8, 8, 8, 8, 6, 6, 6, 6, 6, 6, 6, 6],
            5 => [4, 4, 8, 8, 6, 6, 6, 6, 6, 6, 6, 6],
            6 => [4, 4, 8, 8, 8, 5, 5, 5, 6, 6, 6, 8, 8, 8, 8, 5],
            7 => [4, 4, 8, 8, 8, 8, 8, 7, 7, 5, 6, 8, 8, 8, 8, 5],
            var _ => throw new InvalidOperationException(message: "Unsupported BCPack mode.")
        };

        var paired = stride == 16;
        var blocks = destination.Length / stride;
        Span<BcPackEntropyLane> lanes = stackalloc BcPackEntropyLane[16];
        Span<byte> even = stackalloc byte[16];
        Span<byte> odd = stackalloc byte[16];
        Span<byte> record = stackalloc byte[32];

        var reader = new BcPackEntropyReader(
            source: compressed,
            lanes: lanes,
            widths: widths,
            expectedUnits: destination.Length / 8,
            exactTables: tables);

        var plainHistory = format < 6
            ? new byte[256 * 40]
            : Array.Empty<byte>();

        var bc6History = format == 6
            ? new ushort[256 * BcPackBc6Reconstruction.HistoryWords]
            : Array.Empty<ushort>();

        var bc7History = format == 7
            ? new ushort[256 * 59]
            : Array.Empty<ushort>();

        for (var block = 0; block < blocks; block++)
        {
            failedBlock = block;
            failure = "entropy-unit";

            if (!reader.TryReadUnit(symbols: even[..widths.Length])
                || (paired && !reader.TryReadUnit(symbols: odd[..widths.Length])))
            {
                return false;
            }

            for (var lane = 0; lane < widths.Length; lane++)
            {
                record[index: lane
                    * (paired
                        ? 2
                        : 1)] = even[index: lane];

                if (paired)
                {
                    record[index: lane * 2 + 1] = odd[index: lane];
                }
            }

            failure = "block-reconstruction";

            var output = destination.Slice(
                start: block * stride,
                length: stride);

            if (format == 7)
            {
                if (!BcPackBc7Reconstruction.TryBlock(
                        record: record,
                        block: block,
                        history: bc7History,
                        destination: output,
                        tables: tables))
                {
                    return false;
                }
            }
            else if (format == 6)
            {
                if (!BcPackBc6Reconstruction.TryBlock(
                        record: record,
                        block: block,
                        history: bc6History,
                        output: output,
                        tables: tables))
                {
                    return false;
                }
            }
            else if (!TryPlain(
                         format: format,
                         record: record,
                         block: block,
                         history: plainHistory,
                         output: output,
                         tables: tables))
            {
                return false;
            }
        }

        failure = "entropy-finish";
        failedBlock = blocks;

        if (!reader.TryFinish())
        {
            return false;
        }

        failure = "none";
        failedBlock = -1;

        return true;
    }

    internal static int ZigZag(
        int value)
    {
        return (value >> 1) ^ -(value & 1);
    }

    internal static int Interleave(
        int even,
        int odd)
    {
        var result = 0;

        for (var bit = 0; bit < 4; bit++)
        {
            result |= ((even >> bit) & 1) << (2 * bit);
            result |= ((odd >> bit) & 1) << (2 * bit + 1);
        }

        return result;
    }

    internal static (int Endpoint, int Index) References(
        ReadOnlySpan<byte> record,
        bool paired)
    {
        var delta = paired
            ? Interleave(
                even: record[index: 0],
                odd: record[index: 1])
            : record[index: 0];

        var indices = paired
            ? Interleave(
                even: record[index: 2],
                odd: record[index: 3])
            : record[index: 1];

        return ((indices + ZigZag(value: delta)) & 255, indices);
    }

    private static bool TryPlain(
        int format,
        ReadOnlySpan<byte> record,
        int block,
        Span<byte> history,
        Span<byte> output,
        BcPackExactTables tables)
    {
        var epCount = format switch { 1 => 6, 3 => 8, 4 => 2, var _ => 4 };

        var ixCount = format is 1 or 4
            ? 16
            : 32;

        (var epDistance, var ixDistance) = References(
            record: record,
            paired: format is 3 or 5);

        Span<byte> epBase = stackalloc byte[8];
        Span<byte> ixBase = stackalloc byte[32];
        epBase.Clear();
        ixBase.Clear();

        if (epDistance != 0)
        {
            var reference = epDistance <= block
                ? history.Slice(
                    start: ((block - epDistance) & 255) * 40,
                    length: 8)
                : tables
                    .PlainDictionary(
                        format: format,
                        entry: epDistance - block - 1)[..epCount];

            reference[..epCount]
                .CopyTo(destination: epBase);
        }

        if (ixDistance != 0)
        {
            var reference = ixDistance <= block
                ? history.Slice(
                    start: ((block - ixDistance) & 255) * 40 + 8,
                    length: ixCount)
                : tables
                    .PlainDictionary(
                        format: format,
                        entry: ixDistance - block - 1)
                    .Slice(
                        start: epCount,
                        length: ixCount);

            reference.CopyTo(destination: ixBase);
        }

        Span<byte> residual = stackalloc byte[8];
        Span<byte> indices = stackalloc byte[32];
        residual.Clear();
        indices.Clear();

        if (format == 1)
        {
            record
                .Slice(
                    start: 2,
                    length: 6)
                .CopyTo(destination: residual);

            Quads(
                tables: tables,
                format: format,
                symbols: record.Slice(
                    start: 8,
                    length: 4),
                indices: indices);
        }
        else if (format == 3)
        {
            residual[index: 0] = record[index: 14];
            residual[index: 1] = record[index: 16];
            residual[index: 2] = record[index: 18];
            residual[index: 3] = record[index: 15];
            residual[index: 4] = record[index: 17];
            residual[index: 5] = record[index: 19];
            residual[index: 6] = record[index: 4];
            residual[index: 7] = record[index: 5];

            Pairs(
                tables: tables,
                format: format,
                symbols: record.Slice(
                    start: 6,
                    length: 8),
                indices: indices);

            Quads(
                tables: tables,
                format: format,
                symbols: record.Slice(
                    start: 20,
                    length: 4),
                indices: indices[16..]);
        }
        else if (format == 4)
        {
            record
                .Slice(
                    start: 2,
                    length: 2)
                .CopyTo(destination: residual);

            Pairs(
                tables: tables,
                format: format,
                symbols: record.Slice(
                    start: 4,
                    length: 8),
                indices: indices);
        }
        else
        {
            record
                .Slice(
                    start: 4,
                    length: 4)
                .CopyTo(destination: residual);

            Pairs(
                tables: tables,
                format: format,
                symbols: record.Slice(
                    start: 8,
                    length: 16),
                indices: indices);
        }

        for (var i = 0; i < epCount; i++)
        {
            var mask = format is 1 or 3 && i < 6
                ? i % 3 == 1
                    ? 63
                    : 31
                : 255;

            epBase[index: i] = (byte)((epBase[index: i] + ZigZag(value: residual[index: i])) & mask);
        }

        for (var i = 0; i < ixCount; i++)
        {
            var mask = format == 1 || (format == 3 && i >= 16)
                ? 3
                : 7;

            indices[index: i] = (byte)((indices[index: i] + ixBase[index: i]) & mask);
        }

        // Preserve format-domain values, not BC-packed selector codes, in the predictor history.
        var target = history.Slice(
            start: (block & 255) * 40,
            length: 40);

        epBase.CopyTo(destination: target);
        indices.CopyTo(destination: target[8..]);

        switch (format)
        {
            case 1:

                PackColor(
                    e: epBase,
                    indices: indices,
                    output: output); break;

            case 3:

                PackAlpha(
                    e0: epBase[index: 6],
                    e1: epBase[index: 7],
                    indices: indices,
                    output: output);

                PackColor(
                    e: epBase,
                    indices: indices[16..],
                    output: output[8..]);

                break;

            case 4:

                PackAlpha(
                    e0: epBase[index: 0],
                    e1: epBase[index: 1],
                    indices: indices,
                    output: output); break;

            case 5:

                PackAlpha(
                    e0: epBase[index: 0],
                    e1: epBase[index: 1],
                    indices: indices,
                    output: output);

                PackAlpha(
                    e0: epBase[index: 2],
                    e1: epBase[index: 3],
                    indices: indices[16..],
                    output: output[8..]);

                break;

            default: return false;
        }

        return true;
    }

    private static void Quads(
        BcPackExactTables tables,
        int format,
        ReadOnlySpan<byte> symbols,
        Span<byte> indices)
    {
        for (var quad = 0; quad < 4; quad++)
        {
            var rank = tables.Rank(
                format: format,
                alpha: false,
                symbol: symbols[index: quad]);

            var start = quad / 2 * 8 + quad % 2 * 2;
            indices[index: start] = (byte)(rank & 3);
            indices[index: start + 1] = (byte)((rank >> 2) & 3);
            indices[index: start + 4] = (byte)((rank >> 4) & 3);
            indices[index: start + 5] = (byte)(rank >> 6);
        }
    }

    private static void Pairs(
        BcPackExactTables tables,
        int format,
        ReadOnlySpan<byte> symbols,
        Span<byte> indices)
    {
        for (var pair = 0; pair < symbols.Length; pair++)
        {
            var rank = tables.Rank(
                format: format,
                alpha: true,
                symbol: (byte)(symbols[index: pair] & 63));

            indices[index: pair * 2] = (byte)(rank & 7);
            indices[index: pair * 2 + 1] = (byte)((rank >> 4) & 7);
        }
    }

    private static void PackColor(
        ReadOnlySpan<byte> e,
        ReadOnlySpan<byte> indices,
        Span<byte> output)
    {
        ReadOnlySpan<byte> codes = [0, 2, 3, 1];
        uint packed = 0;

        for (var pixel = 0; pixel < 16; pixel++)
        {
            packed |= (uint)codes[index: indices[index: pixel]] << (2 * pixel);
        }

        BinaryPrimitives.WriteUInt16LittleEndian(
            destination: output,
            value: (ushort)((e[index: 0] << 11) | (e[index: 1] << 5) | e[index: 2]));

        BinaryPrimitives.WriteUInt16LittleEndian(
            destination: output[2..],
            value: (ushort)((e[index: 3] << 11) | (e[index: 4] << 5) | e[index: 5]));

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: output[4..],
            value: packed);
    }

    private static void PackAlpha(
        byte e0,
        byte e1,
        ReadOnlySpan<byte> indices,
        Span<byte> output)
    {
        ReadOnlySpan<byte> codes = [0, 2, 3, 4, 5, 6, 7, 1];
        ulong packed = (uint)(e0 ^ 128) | ((uint)(e1 ^ 128) << 8);

        for (var pixel = 0; pixel < 16; pixel++)
        {
            packed |= (ulong)codes[index: indices[index: pixel]] << (16 + 3 * pixel);
        }

        BinaryPrimitives.WriteUInt64LittleEndian(
            destination: output,
            value: packed);
    }

    internal static void Verify()
    {
        var tables = BcPackExactTables.CreateTestTables();
        tables.VerifyEntropyLookup();
        var history = new byte[256 * 40];
        Span<byte> record = stackalloc byte[32];
        Span<byte> output = stackalloc byte[16];
        record.Clear();

        // Independent references: index distance 1 and zero endpoint delta -> dictionary entry 0.
        record[index: 1] = 1;

        if (!TryPlain(
                format: 1,
                record: record,
                block: 0,
                history: history,
                output: output,
                tables: tables)
            || output[index: 1] != 0x18
            || output[index: 4] != 2)
        {
            throw new InvalidOperationException(message: "BC1 dictionary/index reference mismatch.");
        }

        // Same record now references previous block. Add one selector-line residual.
        record[index: 8] = 1;

        if (!TryPlain(
                format: 1,
                record: record,
                block: 1,
                history: history,
                output: output,
                tables: tables)
            || output[index: 4] != 3)
        {
            throw new InvalidOperationException(message: "BC1 selector predictor mismatch.");
        }

        record.Clear();
        record[index: 2] = 2;
        record[index: 3] = 1;
        record[index: 4] = 1;

        if (!TryPlain(
                format: 4,
                record: record,
                block: 0,
                history: history,
                output: output,
                tables: tables)
            || output[index: 0] != 129
            || output[index: 1] != 127
            || output[index: 2] != 2)
        {
            throw new InvalidOperationException(message: "BC4 residual/selector packing mismatch.");
        }

        record.Clear();
        var bc7 = new ushort[256 * 59];

        if (!BcPackBc7Reconstruction.TryBlock(
                record: record,
                block: 0,
                history: bc7,
                destination: output,
                tables: tables)
            || output[index: 0] != 0x40
            || output[1..]
                .ContainsAnyExcept(value: (byte)0))
        {
            throw new InvalidOperationException(message: "BC7 mode-six zero block mismatch.");
        }

        BcPackBc6Reconstruction.Verify(tables: tables);
        Console.WriteLine(value: "[dstorage-probe] Exact BCPack predictor and BC7 packing CPU contracts passed.");
    }
}
