// SPDX-License-Identifier: GPL-3.0-or-later
// Format research: ReTerryDavis/ReVIctory@925ac0a, bcpack.rs (independent C# reconstruction).

using System.Buffers.Binary;

namespace IraRationis.HLE.Storage.BcPack;

internal static class BcPackExactDecoder
{
    internal static bool Supports(ulong mode)
    {
        return mode is 2 or 6 or 8 or 10 or 12 or 14;
    }

    internal static int BlockBytes(ulong mode)
    {
        return mode is 2 or 8 ? 8 : 16;
    }

    internal static bool TryDecode(ulong mode, ReadOnlySpan<byte> compressed, Span<byte> destination,
        BcPackExactTables tables, out string failure, out int failedBlock)
    {
        failure = "invalid-length";
        failedBlock = -1;
        var stride = BlockBytes(mode);

        if (!Supports(mode) || compressed.IsEmpty || destination.IsEmpty || destination.Length % stride != 0)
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
            _ => throw new InvalidOperationException("Unsupported BCPack mode.")
        };
        var paired = stride == 16;
        var blocks = destination.Length / stride;
        Span<BcPackEntropyLane> lanes = stackalloc BcPackEntropyLane[16];
        Span<byte> even = stackalloc byte[16];
        Span<byte> odd = stackalloc byte[16];
        Span<byte> record = stackalloc byte[32];
        var reader = new BcPackEntropyReader(compressed, lanes, widths, destination.Length / 8, tables);
        var plainHistory = format < 6 ? new byte[256 * 40] : Array.Empty<byte>();
        var bc6History = format == 6 ? new ushort[256 * BcPackBc6Reconstruction.HistoryWords] : Array.Empty<ushort>();
        var bc7History = format == 7 ? new ushort[256 * 59] : Array.Empty<ushort>();

        for (var block = 0; block < blocks; block++)
        {
            failedBlock = block;
            failure = "entropy-unit";

            if (!reader.TryReadUnit(even[..widths.Length]) ||
                (paired && !reader.TryReadUnit(odd[..widths.Length])))
            {
                return false;
            }

            for (var lane = 0; lane < widths.Length; lane++)
            {
                record[lane * (paired ? 2 : 1)] = even[lane];

                if (paired)
                {
                    record[lane * 2 + 1] = odd[lane];
                }
            }

            failure = "block-reconstruction";
            var output = destination.Slice(block * stride, stride);

            if (format == 7)
            {
                if (!BcPackBc7Reconstruction.TryBlock(record, block, bc7History, output, tables))
                {
                    return false;
                }
            }
            else if (format == 6)
            {
                if (!BcPackBc6Reconstruction.TryBlock(record, block, bc6History, output, tables))
                {
                    return false;
                }
            }
            else if (!TryPlain(format, record, block, plainHistory, output, tables))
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

    internal static int ZigZag(int value)
    {
        return (value >> 1) ^ -(value & 1);
    }

    internal static int Interleave(int even, int odd)
    {
        var result = 0;

        for (var bit = 0; bit < 4; bit++)
        {
            result |= ((even >> bit) & 1) << (2 * bit);
            result |= ((odd >> bit) & 1) << (2 * bit + 1);
        }

        return result;
    }

    internal static (int Endpoint, int Index) References(ReadOnlySpan<byte> record, bool paired)
    {
        var delta = paired ? Interleave(record[0], record[1]) : record[0];
        var indices = paired ? Interleave(record[2], record[3]) : record[1];

        return ((indices + ZigZag(delta)) & 255, indices);
    }

    private static bool TryPlain(int format, ReadOnlySpan<byte> record, int block, Span<byte> history,
        Span<byte> output, BcPackExactTables tables)
    {
        var epCount = format switch { 1 => 6, 3 => 8, 4 => 2, _ => 4 };
        var ixCount = format is 1 or 4 ? 16 : 32;
        var (epDistance, ixDistance) = References(record, format is 3 or 5);
        Span<byte> epBase = stackalloc byte[8];
        Span<byte> ixBase = stackalloc byte[32];
        epBase.Clear();
        ixBase.Clear();

        if (epDistance != 0)
        {
            var reference = epDistance <= block
                ? history.Slice(((block - epDistance) & 255) * 40, 8)
                : tables.PlainDictionary(format, epDistance - block - 1)[..epCount];
            reference[..epCount].CopyTo(epBase);
        }

        if (ixDistance != 0)
        {
            var reference = ixDistance <= block
                ? history.Slice(((block - ixDistance) & 255) * 40 + 8, ixCount)
                : tables.PlainDictionary(format, ixDistance - block - 1).Slice(epCount, ixCount);
            reference.CopyTo(ixBase);
        }

        Span<byte> residual = stackalloc byte[8];
        Span<byte> indices = stackalloc byte[32];
        residual.Clear();
        indices.Clear();

        if (format == 1)
        {
            record.Slice(2, 6).CopyTo(residual);
            Quads(tables, format, record.Slice(8, 4), indices);
        }
        else if (format == 3)
        {
            residual[0] = record[14];
            residual[1] = record[16];
            residual[2] = record[18];
            residual[3] = record[15];
            residual[4] = record[17];
            residual[5] = record[19];
            residual[6] = record[4];
            residual[7] = record[5];
            Pairs(tables, format, record.Slice(6, 8), indices);
            Quads(tables, format, record.Slice(20, 4), indices[16..]);
        }
        else if (format == 4)
        {
            record.Slice(2, 2).CopyTo(residual);
            Pairs(tables, format, record.Slice(4, 8), indices);
        }
        else
        {
            record.Slice(4, 4).CopyTo(residual);
            Pairs(tables, format, record.Slice(8, 16), indices);
        }

        for (var i = 0; i < epCount; i++)
        {
            var mask = format is 1 or 3 && i < 6 ? i % 3 == 1 ? 63 : 31 : 255;
            epBase[i] = (byte)((epBase[i] + ZigZag(residual[i])) & mask);
        }

        for (var i = 0; i < ixCount; i++)
        {
            var mask = format == 1 || (format == 3 && i >= 16) ? 3 : 7;
            indices[i] = (byte)((indices[i] + ixBase[i]) & mask);
        }

        // Preserve format-domain values, not BC-packed selector codes, in the predictor history.
        var target = history.Slice((block & 255) * 40, 40);
        epBase.CopyTo(target);
        indices.CopyTo(target[8..]);

        switch (format)
        {
            case 1: PackColor(epBase, indices, output); break;

            case 3:
                PackAlpha(epBase[6], epBase[7], indices, output);
                PackColor(epBase, indices[16..], output[8..]);

                break;

            case 4: PackAlpha(epBase[0], epBase[1], indices, output); break;

            case 5:
                PackAlpha(epBase[0], epBase[1], indices, output);
                PackAlpha(epBase[2], epBase[3], indices[16..], output[8..]);

                break;

            default: return false;
        }

        return true;
    }

    private static void Quads(BcPackExactTables tables, int format, ReadOnlySpan<byte> symbols, Span<byte> indices)
    {
        for (var quad = 0; quad < 4; quad++)
        {
            var rank = tables.Rank(format, false, symbols[quad]);
            var start = quad / 2 * 8 + quad % 2 * 2;
            indices[start] = (byte)(rank & 3);
            indices[start + 1] = (byte)((rank >> 2) & 3);
            indices[start + 4] = (byte)((rank >> 4) & 3);
            indices[start + 5] = (byte)(rank >> 6);
        }
    }

    private static void Pairs(BcPackExactTables tables, int format, ReadOnlySpan<byte> symbols, Span<byte> indices)
    {
        for (var pair = 0; pair < symbols.Length; pair++)
        {
            var rank = tables.Rank(format, true, (byte)(symbols[pair] & 63));
            indices[pair * 2] = (byte)(rank & 7);
            indices[pair * 2 + 1] = (byte)((rank >> 4) & 7);
        }
    }

    private static void PackColor(ReadOnlySpan<byte> e, ReadOnlySpan<byte> indices, Span<byte> output)
    {
        ReadOnlySpan<byte> codes = [0, 2, 3, 1];
        uint packed = 0;

        for (var pixel = 0; pixel < 16; pixel++)
        {
            packed |= (uint)codes[indices[pixel]] << (2 * pixel);
        }

        BinaryPrimitives.WriteUInt16LittleEndian(output, (ushort)((e[0] << 11) | (e[1] << 5) | e[2]));
        BinaryPrimitives.WriteUInt16LittleEndian(output[2..], (ushort)((e[3] << 11) | (e[4] << 5) | e[5]));
        BinaryPrimitives.WriteUInt32LittleEndian(output[4..], packed);
    }

    private static void PackAlpha(byte e0, byte e1, ReadOnlySpan<byte> indices, Span<byte> output)
    {
        ReadOnlySpan<byte> codes = [0, 2, 3, 4, 5, 6, 7, 1];
        ulong packed = (uint)(e0 ^ 128) | ((uint)(e1 ^ 128) << 8);

        for (var pixel = 0; pixel < 16; pixel++)
        {
            packed |= (ulong)codes[indices[pixel]] << (16 + 3 * pixel);
        }

        BinaryPrimitives.WriteUInt64LittleEndian(output, packed);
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
        record[1] = 1;

        if (!TryPlain(1, record, 0, history, output, tables) || output[1] != 0x18 || output[4] != 2)
        {
            throw new InvalidOperationException("BC1 dictionary/index reference mismatch.");
        }

        // Same record now references previous block. Add one selector-line residual.
        record[8] = 1;

        if (!TryPlain(1, record, 1, history, output, tables) || output[4] != 3)
        {
            throw new InvalidOperationException("BC1 selector predictor mismatch.");
        }

        record.Clear();
        record[2] = 2;
        record[3] = 1;
        record[4] = 1;

        if (!TryPlain(4, record, 0, history, output, tables) || output[0] != 129 || output[1] != 127 || output[2] != 2)
        {
            throw new InvalidOperationException("BC4 residual/selector packing mismatch.");
        }

        record.Clear();
        var bc7 = new ushort[256 * 59];

        if (!BcPackBc7Reconstruction.TryBlock(record, 0, bc7, output, tables) || output[0] != 0x40 ||
            output[1..].ContainsAnyExcept((byte)0))
        {
            throw new InvalidOperationException("BC7 mode-six zero block mismatch.");
        }

        BcPackBc6Reconstruction.Verify(tables);
        Console.WriteLine("[dstorage-probe] Exact BCPack predictor and BC7 packing CPU contracts passed.");
    }
}
