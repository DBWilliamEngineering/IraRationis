// /*
//  * @file BcPackRgtcDecoder.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Storage\BcPack\BcPackRgtcDecoder.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;

namespace IraRationis.HLE.Storage.BcPack;

// BC4/BC5 reconstruction based on the documented RGTC lane contract; uses IRX's entropy reader.
// Caller owns staging, and may publish only after every lane finishes successfully.
internal static class BcPackRgtcDecoder
{
    internal static bool TryDecode(
        ulong mode,
        ReadOnlySpan<byte> source,
        Span<byte> destination,
        BcPackRgtcTables tables)
    {
        if (mode is not (8 or 10)
            || source.IsEmpty
            || destination.IsEmpty
            || destination.Length
            % (mode == 8
                ? 8
                : 16)
            != 0)
        {
            return false;
        }

        var channels = mode == 8
            ? 1
            : 2;

        var stride = channels * 8;
        Span<BcPackEntropyLane> lanes = stackalloc BcPackEntropyLane[12];
        Span<byte> even = stackalloc byte[12];
        Span<byte> odd = stackalloc byte[12];

        ReadOnlySpan<byte> widths = channels == 1
            ? [8, 8, 8, 8, 6, 6, 6, 6, 6, 6, 6, 6]
            : [4, 4, 8, 8, 6, 6, 6, 6, 6, 6, 6, 6];

        var reader = new BcPackEntropyReader(
            source: source,
            lanes: lanes,
            widths: widths,
            expectedUnits: destination.Length / 8);

        for (var offset = 0; offset < destination.Length; offset += stride)
        {
            if (!reader.TryReadUnit(symbols: even)
                || (channels == 2 && !reader.TryReadUnit(symbols: odd))
                || !TryAssemble(
                    channels: channels,
                    even: even,
                    odd: odd,
                    output: destination,
                    offset: offset,
                    tables: tables))
            {
                return false;
            }
        }

        return reader.TryFinish();
    }

    internal static bool TryAssemble(
        int channels,
        ReadOnlySpan<byte> even,
        ReadOnlySpan<byte> odd,
        Span<byte> output,
        int offset,
        BcPackRgtcTables tables)
    {
        if (channels is not (1 or 2) || even.Length != 12 || (channels == 2 && odd.Length != 12))
        {
            return false;
        }

        var stride = channels * 8;

        if (offset < 0
            || offset % stride != 0
            || offset > output.Length - stride
            || (channels == 2 && (even[index: 0] > 15 || odd[index: 0] > 15)))
        {
            return false;
        }

        var code = (int)even[index: 0];

        if (channels == 2)
        {
            code = 0;

            for (var bit = 0; bit < 4; bit++)
            {
                code |= ((even[index: 0] >> bit) & 1) << (bit * 2);
                code |= ((odd[index: 0] >> bit) & 1) << (bit * 2 + 1);
            }
        }

        var distance = Residual(code: code) & 255;
        var block = offset / stride;
        var endpoints = 0x80808080;

        if (distance != 0)
        {
            if (distance > block)
            {
                if (!tables.TryPreset(
                        slot: block - distance,
                        endpoints: out endpoints))
                {
                    return false;
                }
            }
            else
            {
                var previous = output.Slice(
                    start: (block - distance) * stride,
                    length: stride);

                endpoints = BinaryPrimitives.ReadUInt16LittleEndian(source: previous);

                if (channels == 2)
                {
                    endpoints |= (uint)BinaryPrimitives.ReadUInt16LittleEndian(source: previous[8..]) << 16;
                }
            }
        }

        for (var channel = 0; channel < channels; channel++)
        {
            var shift = channel * 16;
            var e0 = (byte)(((int)(endpoints >> shift) & 255) + Residual(code: even[index: 2 + channel]));

            var e1Code = channels == 1
                ? even[index: 3]
                : odd[index: 2 + channel];

            var e1 = (byte)(((int)(endpoints >> (shift + 8)) & 255) + Residual(code: e1Code));
            ulong indices = 0;

            for (var pair = 0; pair < 8; pair++)
            {
                var symbol = channels == 1
                    ? even[index: 4 + pair]
                    : pair % 2 == 0
                        ? even[index: 4 + channel * 4 + pair / 2]
                        : odd[index: 4 + channel * 4 + pair / 2];

                if (symbol >= 64)
                {
                    return false;
                }

                indices |= (ulong)tables.Pair(symbol: symbol) << (6 * pair);
            }

            BinaryPrimitives.WriteUInt64LittleEndian(
                destination: output.Slice(
                    start: offset + channel * 8,
                    length: 8),
                value: e0 | ((ulong)e1 << 8) | (indices << 16));
        }

        return true;
    }

    private static int Residual(
        int code)
    {
        return (code >> 1) ^ -(code & 1);
    }
}
