/*
 * @file MeshVertexStreams.cs
 * @description Decodes the vertex attribute addressing contract of the captured mesh shader.
 * @author Damon William
 * @date 2026-11-29
 * @details Derived from native instructions 0x012C-0x03AC; not a universal vertex layout.
 */

using System.Buffers.Binary;
using System.Numerics;

namespace IraRationis.Shaders.Mesh;

public readonly record struct MeshVertexStream(
    uint HeaderOffset,
    uint Format,
    uint Stride,
    uint BaseOffset,
    int ElementBytes)
{
    public bool TryGetExtent(uint maximumReference, out ulong end)
    {
        end = 0;

        if (maximumReference > ushort.MaxValue || ElementBytes is not (4 or 8 or 16))
        {
            return false;
        }

        end = BaseOffset + (ulong)Stride * maximumReference + (uint)ElementBytes;

        return true;
    }
}

public static class MeshVertexStreams
{
    public const int HeaderBytes = 128;
    public const int StreamCount = 8;

    public static bool TryReadStream(ReadOnlySpan<byte> header, int stream, out MeshVertexStream result)
    {
        result = default;

        if (header.Length < HeaderBytes || (uint)stream >= StreamCount)
        {
            return false;
        }

        // Two four-component attributes, then six UV sets in native fetch order.
        ReadOnlySpan<uint> offsets = [0x04, 0x30, 0x0C, 0x10, 0x38, 0x3C, 0x40, 0x44];

        var offset = offsets[stream];

        var packed =
            BinaryPrimitives.ReadUInt32LittleEndian(header[(int)offset..]);

        var format = packed & 15U;
        var stride = (packed >> 3) & 60U;
        var baseOffset = (packed >> 7) & 0x01FFFFFCU;

        var bytes = stream switch
        {
            0 => format == 6 ? 4 : 16,
            1 => 4,
            _ => format == 2 ? 8 : 4
        };

        result = new MeshVertexStream(offset, format, stride, baseOffset, bytes);

        return true;
    }

    public static float ReadUvScale(ReadOnlySpan<byte> header)
    {
        return BinaryPrimitives.ReadSingleLittleEndian(header[0x7C..]);
    }

    public static bool TryReadUvStream(ReadOnlySpan<byte> header, int streamIndex, out MeshVertexStream stream)
    {
        const int firstUvStream = 2;
        const uint floatUvFormat = 2;
        const uint packedUvFormat = 8;
        stream = default;

        return streamIndex >= firstUvStream && TryReadStream(header, streamIndex, out stream) &&
               stream.Format is floatUvFormat or packedUvFormat && stream.Stride >= stream.ElementBytes;
    }

    public static bool TryDecodeUv(ReadOnlySpan<byte> element, uint format, float scale, out Vector2 value)
    {
        value = default;

        if (format != 2)
        {
            if (element.Length < 4)
            {
                return false;
            }

            value = new Vector2(LegacyMultiply(Snorm16(BinaryPrimitives.ReadInt16LittleEndian(element)), scale),
                LegacyMultiply(Snorm16(BinaryPrimitives.ReadInt16LittleEndian(element[2..])), scale));
        }
        else
        {
            if (element.Length < 8)
            {
                return false;
            }

            // The raw float branch does not multiply by the packed UV scale.
            value = new Vector2(BinaryPrimitives.ReadSingleLittleEndian(element),
                BinaryPrimitives.ReadSingleLittleEndian(element[4..]));
        }

        return true;
    }

    private static float LegacyMultiply(float value, float scale)
    {
        return value == 0.0f || scale == 0.0f ? 0.0f : value * scale;
    }

    private static float Snorm16(short value)
    {
        return Math.Max(-1.0f, value / 32767.0f);
    }

    public static void VerifyContract()
    {
        Span<byte> header = stackalloc byte[HeaderBytes];

        header.Clear();

        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (256U << 7) | (16U << 3) | 6U);
        BinaryPrimitives.WriteUInt32LittleEndian(header[0x0C..], (512U << 7) | (4U << 3) | 8U);
        BinaryPrimitives.WriteSingleLittleEndian(header[0x7C..], 2.0f);

        if (!TryReadStream(header, 0, out var position) ||
            position != new MeshVertexStream(4, 6, 16, 256, 4) ||
            !position.TryGetExtent(10909, out var end) || end != 174804 ||
            position.TryGetExtent(65536, out _) ||
            !TryReadStream(header, 2, out var uv) || uv != new MeshVertexStream(12, 8, 4, 512, 4) ||
            TryReadStream(header[..^1], 0, out _) || TryReadStream(header, 8, out _))
        {
            throw new InvalidOperationException("Mesh vertex stream address contract failed.");
        }

        Span<byte> element = stackalloc byte[8];

        BinaryPrimitives.WriteInt16LittleEndian(element, short.MinValue);
        BinaryPrimitives.WriteInt16LittleEndian(element[2..], short.MaxValue);

        if (!TryDecodeUv(element, 8, ReadUvScale(header), out var decoded) || decoded != new Vector2(-2, 2))
        {
            throw new InvalidOperationException("Mesh packed UV contract failed.");
        }

        BinaryPrimitives.WriteSingleLittleEndian(element, 0.25f);
        BinaryPrimitives.WriteSingleLittleEndian(element[4..], -0.5f);

        if (!TryDecodeUv(element, 2, 2, out decoded) || decoded != new Vector2(0.25f, -0.5f) ||
            TryDecodeUv(element[..3], 8, 1, out _))
        {
            throw new InvalidOperationException("Mesh raw UV contract failed.");
        }
    }
}
