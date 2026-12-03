// SPDX-License-Identifier: GPL-3.0-or-later
/*
 * @file BcPackBc6Reconstruction.cs
 * @description Reconstructs BC6H blocks from decoded BCPack residual records.
 * @author Damon William
 * @date 2026-12-03
 * @details Format research and console packing behavior adapted from
 * ReTerryDavis/ReVIctory, crates/victory-formats/src/bcpack.rs, BC6H section.
 * No external table bytes are included. The history is request-local.
 */

using System.Buffers.Binary;

namespace IraRationis.HLE.Storage.BcPack;

internal static class BcPackBc6Reconstruction
{
    internal const int HistoryWords = 29;
    private const int ModeIndex = 12;
    private const int SelectorStart = 13;

    private static ReadOnlySpan<byte> Precisions
    {
        get
        {
            return
            [
                10, 5, 5, 5, 7, 6, 6, 6, 11, 5, 4, 4, 11, 4, 5, 4, 11, 4, 4, 5,
                9, 5, 5, 5, 8, 6, 5, 5, 8, 5, 6, 5, 8, 5, 5, 6, 6, 6, 6, 6,
                10, 10, 10, 10, 11, 9, 9, 9, 12, 8, 8, 8, 16, 4, 4, 4
            ];
        }
    }

    private static ReadOnlySpan<byte> ModeCodes
    {
        get
        {
            return [0, 1, 2, 6, 10, 14, 18, 22, 26, 30, 3, 7, 11, 15];
        }
    }

    private static ReadOnlySpan<byte> Anchors
    {
        get
        {
            return
            [
                15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 2, 8, 2, 2, 8, 8, 15, 2, 8, 2, 2, 8,
                8,
                2, 2
            ];
        }
    }

    // Each entry is channel, endpoint, first bit, bit count (four nibbles).
    // Channel 3 encodes the partition. These runs follow the console block packer,
    // including ascending high-base bits for modes 13/14, not an HDR pixel decoder.
    private static ReadOnlySpan<ushort> Fields(int mode)
    {
        return mode switch
        {
            1 =>
            [
                0x1241, 0x2241, 0x2341, 0x000A, 0x100A, 0x200A, 0x0105, 0x1341, 0x1204, 0x1105, 0x2301, 0x1304, 0x2105,
                0x2311, 0x2204, 0x0205, 0x2321, 0x0305, 0x2331, 0x3005
            ],
            2 =>
            [
                0x1251, 0x1341, 0x1351, 0x0007, 0x2301, 0x2311, 0x2241, 0x1007, 0x2251, 0x2321, 0x1241, 0x2007, 0x2331,
                0x2351, 0x2341, 0x0106, 0x1204, 0x1106, 0x1304, 0x2106, 0x2204, 0x0206, 0x0306, 0x3005
            ],
            3 =>
            [
                0x000A, 0x100A, 0x200A, 0x0105, 0x00A1, 0x1204, 0x1104, 0x10A1, 0x2301, 0x1304, 0x2104, 0x20A1, 0x2311,
                0x2204, 0x0205, 0x2321, 0x0305, 0x2331, 0x3005
            ],
            4 =>
            [
                0x000A, 0x100A, 0x200A, 0x0104, 0x00A1, 0x1341, 0x1204, 0x1105, 0x10A1, 0x1304, 0x2104, 0x20A1, 0x2311,
                0x2204, 0x0204, 0x2301, 0x2321, 0x0304, 0x1241, 0x2331, 0x3005
            ],
            5 =>
            [
                0x000A, 0x100A, 0x200A, 0x0104, 0x00A1, 0x2241, 0x1204, 0x1104, 0x10A1, 0x2301, 0x1304, 0x2105, 0x20A1,
                0x2204, 0x0204, 0x2311, 0x2321, 0x0304, 0x2341, 0x2331, 0x3005
            ],
            6 =>
            [
                0x0009, 0x2241, 0x1009, 0x1241, 0x2009, 0x2341, 0x0105, 0x1341, 0x1204, 0x1105, 0x2301, 0x1304, 0x2105,
                0x2311, 0x2204, 0x0205, 0x2321, 0x0305, 0x2331, 0x3005
            ],
            7 =>
            [
                0x0008, 0x1341, 0x2241, 0x1008, 0x2321, 0x1241, 0x2008, 0x2331, 0x2341, 0x0106, 0x1204, 0x1105, 0x2301,
                0x1304, 0x2105, 0x2311, 0x2204, 0x0206, 0x0306, 0x3005
            ],
            8 =>
            [
                0x0008, 0x2301, 0x2241, 0x1008, 0x1251, 0x1241, 0x2008, 0x1351, 0x2341, 0x0105, 0x1341, 0x1204, 0x1106,
                0x1304, 0x2105, 0x2311, 0x2204, 0x0205, 0x2321, 0x0305, 0x2331, 0x3005
            ],
            9 =>
            [
                0x0008, 0x2311, 0x2241, 0x1008, 0x2251, 0x1241, 0x2008, 0x2351, 0x2341, 0x0105, 0x1341, 0x1204, 0x1105,
                0x2301, 0x1304, 0x2106, 0x2204, 0x0205, 0x2321, 0x0305, 0x2331, 0x3005
            ],
            10 =>
            [
                0x0006, 0x1341, 0x2301, 0x2311, 0x2241, 0x1006, 0x1251, 0x2251, 0x2321, 0x1241, 0x2006, 0x1351, 0x2331,
                0x2351, 0x2341, 0x0106, 0x1204, 0x1106, 0x1304, 0x2106, 0x2204, 0x0206, 0x0306, 0x3005
            ],
            11 => [0x000A, 0x100A, 0x200A, 0x010A, 0x110A, 0x210A],
            12 => [0x000A, 0x100A, 0x200A, 0x0109, 0x00A1, 0x1109, 0x10A1, 0x2109, 0x20A1],
            13 => [0x000A, 0x100A, 0x200A, 0x0108, 0x00A2, 0x1108, 0x10A2, 0x2108, 0x20A2],
            14 => [0x000A, 0x100A, 0x200A, 0x0104, 0x00A6, 0x1104, 0x10A6, 0x2104, 0x20A6],
            _ => []
        };
    }

    private static int IndexBits(int mode)
    {
        return mode is >= 1 and <= 10 ? 3 : mode is >= 11 and <= 14 ? 4 : 0;
    }

    private static int SeparateBits(byte low, byte high, int count)
    {
        var value = 0;

        for (var bit = 0; bit < count; bit++)
        {
            value |= ((low >> bit) & 1) << (2 * bit);
            value |= ((high >> bit) & 1) << (2 * bit + 1);
        }

        return value;
    }

    private static int SelectorResidual(byte value, int parity)
    {
        var nibble = 0;

        for (var bit = 0; bit < 4; bit++)
        {
            nibble |= ((value >> (2 * bit + parity)) & 1) << bit;
        }

        return BcPackExactDecoder.ZigZag(nibble);
    }

    private static void ReadReference(int block, int distance, ReadOnlySpan<ushort> history,
        Span<ushort> target, BcPackExactTables tables)
    {
        if (distance == 0)
        {
            target.Clear();
            target[ModeIndex] = 11;
        }
        else if (distance <= block)
        {
            history.Slice(((block - distance) & 255) * HistoryWords, HistoryWords).CopyTo(target);
        }
        else
        {
            tables.ReadBc6Dictionary(distance - block - 1, target);
        }
    }

    internal static bool TryBlock(ReadOnlySpan<byte> record, int block, Span<ushort> history,
        Span<byte> output, BcPackExactTables tables)
    {
        if (record.Length < 32 || output.Length < 16 || block < 0 || history.Length < 256 * HistoryWords)
        {
            return false;
        }

        var mode = record[30] + 1;

        if (mode > 14)
        {
            return false;
        }

        var precision = Precisions.Slice((mode - 1) * 4, 4);
        var two = mode <= 10;
        var (endpointDistance, indexDistance) = BcPackExactDecoder.References(record, true);
        Span<ushort> endpointReference = stackalloc ushort[HistoryWords];
        Span<ushort> indexReference = stackalloc ushort[HistoryWords];
        Span<ushort> value = stackalloc ushort[HistoryWords];
        ReadReference(block, endpointDistance, history, endpointReference, tables);
        ReadReference(block, indexDistance, history, indexReference, tables);
        value.Clear();
        value[ModeIndex] = (ushort)mode;

        for (var endpoint = 0; endpoint < (two ? 4 : 2); endpoint++)
        {
            for (var channel = 0; channel < 3; channel++)
            {
                var index = endpoint * 3 + channel;
                var shift = 16 - precision[endpoint == 0 ? 0 : channel + 1];
                var raw = endpoint < 2
                    ? SeparateBits(record[4 + index * 2], record[5 + index * 2], 8)
                    : record[16 + channel * 2 + endpoint - 2];
                var residual = BcPackExactDecoder.ZigZag(raw);
                value[index] =
                    unchecked((ushort)((endpointReference[index] + (residual << shift)) & (0xffff << shift)));
            }
        }

        if (!two)
        {
            for (var channel = 0; channel < 3; channel++)
            {
                value[6 + channel] =
                    unchecked((ushort)((value[channel] >> (16 - precision[0])) << (16 - precision[1])));
                value[9 + channel] = value[3 + channel];
            }
        }

        var bits = IndexBits(mode);
        var referenceBits = IndexBits(indexReference[ModeIndex]);

        for (var pixel = 0; pixel < 16; pixel++)
        {
            var pair = pixel / 2;
            var parity = pair < 6 ? 1 - (pixel & 1) : pixel & 1;
            var residual = SelectorResidual(record[22 + pair], parity);
            var reference = referenceBits == 0 ? 0 : indexReference[SelectorStart + pixel] << (16 - referenceBits);
            var sum = unchecked((short)(reference + (residual << (16 - bits))));
            value[SelectorStart + pixel] = unchecked((ushort)(sum >> (16 - bits)));
        }

        if (!TryPack(value, record[31] & 31, output))
        {
            return false;
        }

        value.CopyTo(history.Slice((block & 255) * HistoryWords, HistoryWords));

        return true;
    }

    private static bool TryPack(ReadOnlySpan<ushort> value, int partition, Span<byte> output)
    {
        var mode = value[ModeIndex];

        if (mode is < 1 or > 14 || partition is < 0 or > 31)
        {
            return false;
        }

        var precision = Precisions.Slice((mode - 1) * 4, 4);
        var writer = new BitWriter();
        writer.Put(ModeCodes[mode - 1], mode <= 2 ? 2 : 5);

        foreach (var run in Fields(mode))
        {
            var channel = run >> 12;
            var endpoint = (run >> 8) & 15;
            var start = (run >> 4) & 15;
            var count = run & 15;

            if (channel == 3)
            {
                writer.Put(partition, count);
            }
            else
            {
                var shift = 16 - precision[endpoint == 0 ? 0 : channel + 1];
                var field = (value[endpoint * 3 + channel] ^ 0x8000) >> shift;
                writer.Put(field >> start, count);
            }
        }

        var bits = IndexBits(mode);
        var anchors = mode <= 10 ? 1 | (1 << Anchors[partition]) : 1;

        for (var pixel = 0; pixel < 16; pixel++)
        {
            var selector = unchecked((short)value[SelectorStart + pixel]) + (1 << (bits - 1));
            writer.Put(selector, bits - ((anchors >> pixel) & 1));
        }

        return writer.TryWrite(output);
    }

    internal static void Verify(BcPackExactTables tables)
    {
        var history = new ushort[256 * HistoryWords];
        Span<byte> record = stackalloc byte[32];
        Span<byte> output = stackalloc byte[16];

        for (var mode = 1; mode <= 14; mode++)
        {
            record.Clear();
            record[30] = (byte)(mode - 1);

            if (!TryBlock(record, 0, history, output, tables) ||
                (output[0] & (mode <= 2 ? 3 : 31)) != ModeCodes[mode - 1])
            {
                throw new InvalidOperationException($"BC6H mode {mode} packing contract failed.");
            }
        }

        record.Clear();
        record[30] = 14;
        output.Fill(0x5a);

        if (TryBlock(record, 0, history, output, tables) || output.ContainsAnyExcept((byte)0x5a))
        {
            throw new InvalidOperationException("BC6H malformed mode was published.");
        }

        Console.WriteLine("[dstorage-probe] BC6H 14-mode packing and invalid-mode refusal passed (synthetic records).");
    }

    private struct BitWriter
    {
        private UInt128 _value;
        private int _position;
        private bool _invalid;

        internal void Put(int value, int count)
        {
            if (count is < 0 or > 16 || _position > 128 - count)
            {
                _invalid = true;

                return;
            }

            if (count != 0)
            {
                _value |= (UInt128)(uint)(value & ((1 << count) - 1)) << _position;
                _position += count;
            }
        }

        internal readonly bool TryWrite(Span<byte> output)
        {
            if (_invalid || _position != 128 || output.Length < 16)
            {
                return false;
            }

            BinaryPrimitives.WriteUInt64LittleEndian(output, unchecked((ulong)_value));
            BinaryPrimitives.WriteUInt64LittleEndian(output[8..], (ulong)(_value >> 64));

            return true;
        }
    }
}
