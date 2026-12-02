// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;

namespace IraRationis.HLE.Storage.BcPack;

// BC4/BC5 reconstruction based on the documented RGTC lane contract; uses IRX's entropy reader.
// Caller owns staging, and may publish only after every lane finishes successfully.
internal static class BcPackRgtcDecoder
{
    internal static bool TryDecode(ulong mode, ReadOnlySpan<byte> source, Span<byte> destination,
        BcPackRgtcTables tables)
    {
        if (mode is not (8 or 10) || source.IsEmpty || destination.IsEmpty ||
            destination.Length % (mode == 8 ? 8 : 16) != 0)
        {
            return false;
        }

        var channels = mode == 8 ? 1 : 2;
        var stride = channels * 8;
        Span<BcPackEntropyLane> lanes = stackalloc BcPackEntropyLane[12];
        Span<byte> even = stackalloc byte[12];
        Span<byte> odd = stackalloc byte[12];
        ReadOnlySpan<byte> widths = channels == 1
            ? [8, 8, 8, 8, 6, 6, 6, 6, 6, 6, 6, 6]
            : [4, 4, 8, 8, 6, 6, 6, 6, 6, 6, 6, 6];
        var reader = new BcPackEntropyReader(source, lanes, widths, destination.Length / 8);

        for (var offset = 0; offset < destination.Length; offset += stride)
        {
            if (!reader.TryReadUnit(even) || (channels == 2 && !reader.TryReadUnit(odd)) ||
                !TryAssemble(channels, even, odd, destination, offset, tables))
            {
                return false;
            }
        }

        return reader.TryFinish();
    }

    internal static bool TryAssemble(int channels, ReadOnlySpan<byte> even, ReadOnlySpan<byte> odd,
        Span<byte> output, int offset, BcPackRgtcTables tables)
    {
        if (channels is not (1 or 2) || even.Length != 12 || (channels == 2 && odd.Length != 12))
        {
            return false;
        }

        var stride = channels * 8;

        if (offset < 0 || offset % stride != 0 || offset > output.Length - stride ||
            (channels == 2 && (even[0] > 15 || odd[0] > 15)))
        {
            return false;
        }

        var code = (int)even[0];

        if (channels == 2)
        {
            code = 0;

            for (var bit = 0; bit < 4; bit++)
            {
                code |= ((even[0] >> bit) & 1) << (bit * 2);
                code |= ((odd[0] >> bit) & 1) << (bit * 2 + 1);
            }
        }

        var distance = Residual(code) & 255;
        var block = offset / stride;
        var endpoints = 0x80808080;

        if (distance != 0)
        {
            if (distance > block)
            {
                if (!tables.TryPreset(block - distance, out endpoints))
                {
                    return false;
                }
            }
            else
            {
                var previous = output.Slice((block - distance) * stride, stride);
                endpoints = BinaryPrimitives.ReadUInt16LittleEndian(previous);

                if (channels == 2)
                {
                    endpoints |= (uint)BinaryPrimitives.ReadUInt16LittleEndian(previous[8..]) << 16;
                }
            }
        }

        for (var channel = 0; channel < channels; channel++)
        {
            var shift = channel * 16;
            var e0 = (byte)(((int)(endpoints >> shift) & 255) + Residual(even[2 + channel]));
            var e1Code = channels == 1 ? even[3] : odd[2 + channel];
            var e1 = (byte)(((int)(endpoints >> (shift + 8)) & 255) + Residual(e1Code));
            ulong indices = 0;

            for (var pair = 0; pair < 8; pair++)
            {
                var symbol = channels == 1
                    ? even[4 + pair]
                    : pair % 2 == 0
                        ? even[4 + channel * 4 + pair / 2]
                        : odd[4 + channel * 4 + pair / 2];

                if (symbol >= 64)
                {
                    return false;
                }

                indices |= (ulong)tables.Pair(symbol) << (6 * pair);
            }

            BinaryPrimitives.WriteUInt64LittleEndian(output.Slice(offset + channel * 8, 8),
                e0 | ((ulong)e1 << 8) | (indices << 16));
        }

        return true;
    }

    private static int Residual(int code)
    {
        return (code >> 1) ^ -(code & 1);
    }
}
