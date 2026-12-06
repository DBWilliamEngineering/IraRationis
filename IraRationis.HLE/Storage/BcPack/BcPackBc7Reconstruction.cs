// /*
//  * @file BcPackBc7Reconstruction.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Storage\BcPack\BcPackBc7Reconstruction.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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

    private static bool HasPBits(
        int mode)
    {
        return mode is 0 or 1 or 3 or 6 or 7;
    }

    internal static bool TryBlock(
        ReadOnlySpan<byte> record,
        int block,
        Span<ushort> history,
        Span<byte> destination,
        BcPackExactTables tables)
    {
        var control = tables.Control(index: ((record[index: 31] & 15) << 5) | (record[index: 30] & 31));
        var mode = control & 7;
        var subsets = (control >> 6) & 3;
        var rotation = (control >> 3) & 3;
        var partition = (control >> 8) & 63;

        if (control == 0
            || subsets != SubsetCounts[index: mode]
            || (rotation != 0 && mode is not (4 or 5))
            || (mode == 0 && partition >= 16))
        {
            return false;
        }

        Span<byte> precision = stackalloc byte[4];

        EndpointBits
            .Slice(
                start: mode * 4,
                length: 4)
            .CopyTo(destination: precision);

        if (rotation != 0)
        {
            (precision[index: 3], precision[index: rotation - 1])
                = (precision[index: rotation - 1], precision[index: 3]);
        }
        else if (HasPBits(mode: mode))
        {
            precision[index: 0]++;
        }

        (var epDistance, var ixDistance) = BcPackExactDecoder.References(
            record: record,
            paired: true);

        Span<ushort> zero = stackalloc ushort[HistoryWords];
        zero.Clear();

        var epRef = Reference(
            block: block,
            distance: epDistance,
            history: history,
            zero: zero,
            tables: tables);

        var ixRef = Reference(
            block: block,
            distance: ixDistance,
            history: history,
            zero: zero,
            tables: tables);

        Span<ushort> value = stackalloc ushort[HistoryWords];
        value.Clear();
        value[index: 0] = control;
        Span<byte> residual = stackalloc byte[24];
        residual.Clear();

        record
            .Slice(
                start: 4,
                length: 8)
            .CopyTo(destination: residual);

        record
            .Slice(
                start: 12,
                length: 8)
            .CopyTo(destination: residual[8..]);

        if (subsets == 3)
        {
            residual[index: 16] = record[index: 20];
            residual[index: 17] = record[index: 21];
            residual[index: 18] = record[index: 10];
            residual[index: 19] = record[index: 11];
            residual[index: 20] = record[index: 18];
            residual[index: 21] = record[index: 19];
            residual[index: 6] = 0;
            residual[index: 7] = 0;
            residual[index: 14] = 0;
            residual[index: 15] = 0;
        }

        var common = Math.Min(
            val1: subsets,
            val2: (epRef[index: 0] >> 6) & 3);

        for (var row = 0; row < subsets; row++)
        {
            for (var col = 0; col < 8; col++)
            {
                var bits = precision[index: col / 2];

                if (bits == 0)
                {
                    continue;
                }

                var shift = 16 - bits;
                var mask = (0xffff << shift) & 0xffff;

                var referenceRow = row < common
                    ? row
                    : 0;

                var baseline = epRef[index: 1 + referenceRow * 8 + col] & mask;

                value[index: 1 + row * 8 + col] = unchecked((ushort)(baseline
                    + (BcPackExactDecoder.ZigZag(value: residual[index: row * 8 + col])
                        << shift)));
            }
        }

        for (var set = 0; set < 2; set++)
        {
            var bits = IndexBits[index: mode * 2 + set];
            value[index: 25 + set] = bits;

            if (bits == 0)
            {
                continue;
            }

            ReadOnlySpan<byte> offsets = set == 0
                ? [22, 24, 26, 28]
                : [12, 14, 16, 20];

            var previousBits = ixRef[index: 25 + set];
            var shift = 16 - bits;

            for (var group = 0; group < 4; group++)
            {
                for (var item = 0; item < 2; item++)
                {
                    var raw = record[index: offsets[index: group] + item];

                    for (var half = 0; half < 2; half++)
                    {
                        var parity = group < 3
                            ? 1 - half
                            : half;

                        var nibble = 0;

                        for (var b = 0; b < 4; b++)
                        {
                            nibble |= ((raw >> (2 * b + parity)) & 1) << b;
                        }

                        var index = 27 + set * 16 + group * 4 + item * 2 + half;

                        var reference = previousBits is > 0 and <= 16
                            ? ixRef[index: index] << (16 - previousBits)
                            : 0;

                        var sum = unchecked((short)((BcPackExactDecoder.ZigZag(value: nibble) << shift) + reference));
                        value[index: index] = unchecked((ushort)(sum >> shift));
                    }
                }
            }
        }

        // Write before publishing history: malformed block must not be a predictor.
        if (!TryPack(
                block: value,
                precision: precision,
                output: destination))
        {
            return false;
        }

        value.CopyTo(
            destination: history.Slice(
                start: (block & 255) * HistoryWords,
                length: HistoryWords));

        return true;
    }

    private static ReadOnlySpan<ushort> Reference(
        int block,
        int distance,
        ReadOnlySpan<ushort> history,
        ReadOnlySpan<ushort> zero,
        BcPackExactTables tables)
    {
        return distance == 0
            ? zero
            : distance <= block
                ? history.Slice(
                    start: ((block - distance) & 255) * HistoryWords,
                    length: HistoryWords)
                : tables.Bc7Dictionary(entry: distance - block - 1);
    }

    private static bool TryPack(
        ReadOnlySpan<ushort> block,
        ReadOnlySpan<byte> precision,
        Span<byte> output)
    {
        var control = block[index: 0];
        var mode = control & 7;
        var subsets = (control >> 6) & 3;
        var rotation = (control >> 3) & 3;
        var partition = (control >> 8) & 63;
        var writer = new BlockWriter();

        writer.Put(
            value: 1 << mode,
            bits: mode + 1);

        if (mode is 0 or 1 or 2 or 3 or 7)
        {
            writer.Put(
                value: partition,
                bits: mode == 0
                    ? 4
                    : 6);
        }
        else if (mode is 4 or 5)
        {
            writer.Put(
                value: rotation,
                bits: 2);

            if (mode == 4)
            {
                writer.Put(
                    value: (control >> 5) & 1,
                    bits: 1);
            }
        }

        Span<int> order = stackalloc int[] { 0, 1, 2, 3 };

        if (rotation != 0)
        {
            (order[index: 3], order[index: rotation - 1]) = (order[index: rotation - 1], order[index: 3]);
        }

        var endpoints = subsets * 2;

        foreach (var channel in order)
        {
            var p = precision[index: channel];

            if (p == 0)
            {
                continue;
            }

            var drop = channel == 0 && HasPBits(mode: mode)
                ? 1
                : 0;

            for (var e = 0; e < endpoints; e++)
            {
                var raw = block[index: 1 + e / 2 * 8 + channel * 2 + e % 2] >> (16 - p);

                writer.Put(
                    value: raw >> drop,
                    bits: p - drop);
            }
        }

        if (mode == 1)
        {
            for (var row = 0; row < subsets; row++)
            {
                writer.Put(
                    value: (block[index: 1 + row * 8] >> (16 - precision[index: 0])) & 1,
                    bits: 1);
            }
        }
        else if (HasPBits(mode: mode))
        {
            for (var e = 0; e < endpoints; e++)
            {
                writer.Put(
                    value: (block[index: 1 + e / 2 * 8 + e % 2] >> (16 - precision[index: 0])) & 1,
                    bits: 1);
            }
        }

        var anchors = subsets switch
        {
            2 => 1 | (1 << AnchorTwo[index: partition]),
            3 => 1 | (1 << AnchorThreeA[index: partition]) | (1 << AnchorThreeB[index: partition]),
            var _ => 1
        };

        if (mode == 4)
        {
            PackIndices(
                block: block,
                set: 1,
                anchors: anchors,
                writer: ref writer);

            PackIndices(
                block: block,
                set: 0,
                anchors: anchors,
                writer: ref writer);
        }
        else
        {
            PackIndices(
                block: block,
                set: 0,
                anchors: anchors,
                writer: ref writer);

            if (mode == 5)
            {
                PackIndices(
                    block: block,
                    set: 1,
                    anchors: anchors,
                    writer: ref writer);
            }
        }

        return writer.TryWrite(output: output);
    }

    private static void PackIndices(
        ReadOnlySpan<ushort> block,
        int set,
        int anchors,
        ref BlockWriter writer)
    {
        for (var pixel = 0; pixel < 16; pixel++)
        {
            writer.Put(
                value: block[index: 27 + set * 16 + pixel],
                bits: block[index: 25 + set] - ((anchors >> pixel) & 1));
        }
    }

    private struct BlockWriter
    {
        private UInt128 _data;

        private int _bits;

        private bool _invalid;

        internal void Put(
            int value,
            int bits)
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

        internal readonly bool TryWrite(
            Span<byte> output)
        {
            if (_invalid || _bits != 128 || output.Length < 16)
            {
                return false;
            }

            BinaryPrimitives.WriteUInt64LittleEndian(
                destination: output,
                value: unchecked((ulong)_data));

            BinaryPrimitives.WriteUInt64LittleEndian(
                destination: output[8..],
                value: (ulong)(_data >> 64));

            return true;
        }
    }
}
