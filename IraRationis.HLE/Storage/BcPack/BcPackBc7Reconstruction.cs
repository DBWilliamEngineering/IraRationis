// SPDX-License-Identifier: GPL-3.0-or-later
// BC7 public block layout; predictor format reference: ReTerryDavis/ReVIctory@925ac0a.

using System.Buffers.Binary;

namespace IraRationis.HLE.Storage.BcPack;

internal static class BcPackBc7Reconstruction
{
    private const int HistoryWords = 59;

    private static ReadOnlySpan<byte> EndpointBits
    {
        get
        {
            return
            [
                4, 4, 4, 0, 6, 6, 6, 0, 5, 5, 5, 0, 7, 7, 7, 0,
                5, 5, 5, 6, 7, 7, 7, 8, 7, 7, 7, 7, 5, 5, 5, 5
            ];
        }
    }

    private static ReadOnlySpan<byte> IndexBits
    {
        get
        {
            return [3, 0, 3, 0, 2, 0, 2, 0, 3, 2, 2, 2, 4, 0, 2, 0];
        }
    }

    private static ReadOnlySpan<byte> SubsetCounts
    {
        get
        {
            return [3, 2, 3, 2, 1, 1, 1, 2];
        }
    }

    private static ReadOnlySpan<byte> AnchorTwo
    {
        get
        {
            return
            [
                15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15,
                15, 2, 8, 2, 2, 8, 8, 15, 2, 8, 2, 2, 8, 8, 2, 2, 15, 15, 6, 8, 2, 8, 15, 15, 2, 8, 2, 2, 2, 15, 15, 6,
                6,
                2, 6, 8, 15, 15, 2, 2, 15, 15, 15, 15, 15, 2, 2, 15
            ];
        }
    }

    private static ReadOnlySpan<byte> AnchorThreeA
    {
        get
        {
            return
            [
                3, 3, 15, 15, 8, 3, 15, 15, 8, 8, 6, 6, 6, 5, 3, 3,
                3, 3, 8, 15, 3, 3, 6, 10, 5, 8, 8, 6, 8, 5, 15, 15, 8, 15, 3, 5, 6, 10, 8, 15, 15, 3, 15, 5, 15, 15, 15,
                15,
                3, 15, 5, 5, 5, 8, 5, 10, 5, 10, 8, 13, 15, 12, 3, 3
            ];
        }
    }

    private static ReadOnlySpan<byte> AnchorThreeB
    {
        get
        {
            return
            [
                15, 8, 8, 3, 15, 15, 3, 8, 15, 15, 15, 15, 15, 15, 15, 8,
                15, 8, 15, 3, 15, 8, 15, 8, 3, 15, 6, 10, 15, 15, 10, 8, 15, 3, 15, 10, 10, 8, 9, 10, 6, 15, 8, 15, 3,
                6, 6,
                8, 15, 3, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 3, 15, 15, 8
            ];
        }
    }

    private static bool HasPBits(int mode)
    {
        return mode is 0 or 1 or 3 or 6 or 7;
    }

    internal static bool TryBlock(ReadOnlySpan<byte> record, int block, Span<ushort> history,
        Span<byte> destination, BcPackExactTables tables)
    {
        var control = tables.Control(((record[31] & 15) << 5) | (record[30] & 31));
        var mode = control & 7;
        var subsets = (control >> 6) & 3;
        var rotation = (control >> 3) & 3;
        var partition = (control >> 8) & 63;

        if (control == 0 || subsets != SubsetCounts[mode] ||
            (rotation != 0 && mode is not (4 or 5)) || (mode == 0 && partition >= 16))
        {
            return false;
        }

        Span<byte> precision = stackalloc byte[4];
        EndpointBits.Slice(mode * 4, 4).CopyTo(precision);

        if (rotation != 0)
        {
            (precision[3], precision[rotation - 1]) = (precision[rotation - 1], precision[3]);
        }
        else if (HasPBits(mode))
        {
            precision[0]++;
        }

        var (epDistance, ixDistance) = BcPackExactDecoder.References(record, true);
        Span<ushort> zero = stackalloc ushort[HistoryWords];
        zero.Clear();
        var epRef = Reference(block, epDistance, history, zero, tables);
        var ixRef = Reference(block, ixDistance, history, zero, tables);
        Span<ushort> value = stackalloc ushort[HistoryWords];
        value.Clear();
        value[0] = control;
        Span<byte> residual = stackalloc byte[24];
        residual.Clear();
        record.Slice(4, 8).CopyTo(residual);
        record.Slice(12, 8).CopyTo(residual[8..]);

        if (subsets == 3)
        {
            residual[16] = record[20];
            residual[17] = record[21];
            residual[18] = record[10];
            residual[19] = record[11];
            residual[20] = record[18];
            residual[21] = record[19];
            residual[6] = 0;
            residual[7] = 0;
            residual[14] = 0;
            residual[15] = 0;
        }

        var common = Math.Min(subsets, (epRef[0] >> 6) & 3);

        for (var row = 0; row < subsets; row++)
        {
            for (var col = 0; col < 8; col++)
            {
                var bits = precision[col / 2];

                if (bits == 0)
                {
                    continue;
                }

                var shift = 16 - bits;
                var mask = (0xffff << shift) & 0xffff;
                var referenceRow = row < common ? row : 0;
                var baseline = epRef[1 + referenceRow * 8 + col] & mask;
                value[1 + row * 8 + col] = unchecked((ushort)(baseline +
                                                              (BcPackExactDecoder.ZigZag(residual[row * 8 + col])
                                                               << shift)));
            }
        }

        for (var set = 0; set < 2; set++)
        {
            var bits = IndexBits[mode * 2 + set];
            value[25 + set] = bits;

            if (bits == 0)
            {
                continue;
            }

            ReadOnlySpan<byte> offsets = set == 0 ? [22, 24, 26, 28] : [12, 14, 16, 20];
            var previousBits = ixRef[25 + set];
            var shift = 16 - bits;

            for (var group = 0; group < 4; group++)
            {
                for (var item = 0; item < 2; item++)
                {
                    var raw = record[offsets[group] + item];

                    for (var half = 0; half < 2; half++)
                    {
                        var parity = group < 3 ? 1 - half : half;
                        var nibble = 0;

                        for (var b = 0; b < 4; b++)
                        {
                            nibble |= ((raw >> (2 * b + parity)) & 1) << b;
                        }

                        var index = 27 + set * 16 + group * 4 + item * 2 + half;
                        var reference = previousBits is > 0 and <= 16 ? ixRef[index] << (16 - previousBits) : 0;
                        var sum = unchecked((short)((BcPackExactDecoder.ZigZag(nibble) << shift) + reference));
                        value[index] = unchecked((ushort)(sum >> shift));
                    }
                }
            }
        }

        // Write before publishing history: malformed block must not be a predictor.
        if (!TryPack(value, precision, destination))
        {
            return false;
        }

        value.CopyTo(history.Slice((block & 255) * HistoryWords, HistoryWords));

        return true;
    }

    private static ReadOnlySpan<ushort> Reference(int block, int distance, ReadOnlySpan<ushort> history,
        ReadOnlySpan<ushort> zero, BcPackExactTables tables)
    {
        return distance == 0
            ? zero
            : distance <= block
                ? history.Slice(((block - distance) & 255) * HistoryWords, HistoryWords)
                : tables.Bc7Dictionary(distance - block - 1);
    }

    private static bool TryPack(ReadOnlySpan<ushort> block, ReadOnlySpan<byte> precision, Span<byte> output)
    {
        var control = block[0];
        var mode = control & 7;
        var subsets = (control >> 6) & 3;
        var rotation = (control >> 3) & 3;
        var partition = (control >> 8) & 63;
        var writer = new BlockWriter();
        writer.Put(1 << mode, mode + 1);

        if (mode is 0 or 1 or 2 or 3 or 7)
        {
            writer.Put(partition, mode == 0 ? 4 : 6);
        }
        else if (mode is 4 or 5)
        {
            writer.Put(rotation, 2);

            if (mode == 4)
            {
                writer.Put((control >> 5) & 1, 1);
            }
        }

        Span<int> order = stackalloc int[] { 0, 1, 2, 3 };

        if (rotation != 0)
        {
            (order[3], order[rotation - 1]) = (order[rotation - 1], order[3]);
        }

        var endpoints = subsets * 2;

        foreach (var channel in order)
        {
            var p = precision[channel];

            if (p == 0)
            {
                continue;
            }

            var drop = channel == 0 && HasPBits(mode) ? 1 : 0;

            for (var e = 0; e < endpoints; e++)
            {
                var raw = block[1 + e / 2 * 8 + channel * 2 + e % 2] >> (16 - p);
                writer.Put(raw >> drop, p - drop);
            }
        }

        if (mode == 1)
        {
            for (var row = 0; row < subsets; row++)
            {
                writer.Put((block[1 + row * 8] >> (16 - precision[0])) & 1, 1);
            }
        }
        else if (HasPBits(mode))
        {
            for (var e = 0; e < endpoints; e++)
            {
                writer.Put((block[1 + e / 2 * 8 + e % 2] >> (16 - precision[0])) & 1, 1);
            }
        }

        var anchors = subsets switch
        {
            2 => 1 | (1 << AnchorTwo[partition]),
            3 => 1 | (1 << AnchorThreeA[partition]) | (1 << AnchorThreeB[partition]),
            _ => 1
        };

        if (mode == 4)
        {
            PackIndices(block, 1, anchors, ref writer);
            PackIndices(block, 0, anchors, ref writer);
        }
        else
        {
            PackIndices(block, 0, anchors, ref writer);

            if (mode == 5)
            {
                PackIndices(block, 1, anchors, ref writer);
            }
        }

        return writer.TryWrite(output);
    }

    private static void PackIndices(ReadOnlySpan<ushort> block, int set, int anchors, ref BlockWriter writer)
    {
        for (var pixel = 0; pixel < 16; pixel++)
        {
            writer.Put(block[27 + set * 16 + pixel], block[25 + set] - ((anchors >> pixel) & 1));
        }
    }

    private struct BlockWriter
    {
        private UInt128 _data;
        private int _bits;
        private bool _invalid;

        internal void Put(int value, int bits)
        {
            if (bits < 0 || bits > 8 || _bits > 128 - bits)
            {
                _invalid = true;

                return;
            }

            if (bits > 0)
            {
                _data |= (UInt128)(uint)(value & ((1 << bits) - 1)) << _bits;
                _bits += bits;
            }
        }

        internal readonly bool TryWrite(Span<byte> output)
        {
            if (_invalid || _bits != 128 || output.Length < 16)
            {
                return false;
            }

            BinaryPrimitives.WriteUInt64LittleEndian(output, unchecked((ulong)_data));
            BinaryPrimitives.WriteUInt64LittleEndian(output[8..], (ulong)(_data >> 64));

            return true;
        }
    }
}
