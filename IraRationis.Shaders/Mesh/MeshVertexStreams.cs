// /*
//  * @file MeshVertexStreams.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Mesh\MeshVertexStreams.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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
    public bool TryGetExtent(
        uint maximumReference,
        out ulong end)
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

    public static bool TryReadStream(
        ReadOnlySpan<byte> header,
        int stream,
        out MeshVertexStream result)
    {
        result = default(MeshVertexStream);

        if (header.Length < HeaderBytes || (uint)stream >= StreamCount)
        {
            return false;
        }

        // Two four-component attributes, then six UV sets in native fetch order.
        ReadOnlySpan<uint> offsets = [0x04, 0x30, 0x0C, 0x10, 0x38, 0x3C, 0x40, 0x44];

        var offset = offsets[index: stream];

        var packed =
            BinaryPrimitives.ReadUInt32LittleEndian(source: header[(int)offset..]);

        var format = packed & 15U;
        var stride = (packed >> 3) & 60U;
        var baseOffset = (packed >> 7) & 0x01FFFFFCU;

        var bytes = stream switch
        {
            0 => format == 6
                ? 4
                : 16,
            1 => 4,
            var _ => format == 2
                ? 8
                : 4
        };

        result = new MeshVertexStream(
            HeaderOffset: offset,
            Format: format,
            Stride: stride,
            BaseOffset: baseOffset,
            ElementBytes: bytes);

        return true;
    }

    public static float ReadUvScale(
        ReadOnlySpan<byte> header)
    {
        return BinaryPrimitives.ReadSingleLittleEndian(source: header[0x7C..]);
    }

    public static bool TryReadUvStream(
        ReadOnlySpan<byte> header,
        int streamIndex,
        out MeshVertexStream stream)
    {
        const int firstUvStream = 2;
        const uint floatUvFormat = 2;
        const uint packedUvFormat = 8;
        stream = default(MeshVertexStream);

        return streamIndex >= firstUvStream
            && TryReadStream(
                header: header,
                stream: streamIndex,
                result: out stream)
            && stream.Format is floatUvFormat or packedUvFormat
            && stream.Stride >= stream.ElementBytes;
    }

    public static bool TryDecodeUv(
        ReadOnlySpan<byte> element,
        uint format,
        float scale,
        out Vector2 value)
    {
        value = default(Vector2);

        if (format != 2)
        {
            if (element.Length < 4)
            {
                return false;
            }

            value = new Vector2(
                x: LegacyMultiply(
                    value: Snorm16(value: BinaryPrimitives.ReadInt16LittleEndian(source: element)),
                    scale: scale),
                y: LegacyMultiply(
                    value: Snorm16(value: BinaryPrimitives.ReadInt16LittleEndian(source: element[2..])),
                    scale: scale));
        }
        else
        {
            if (element.Length < 8)
            {
                return false;
            }

            // The raw float branch does not multiply by the packed UV scale.
            value = new Vector2(
                x: BinaryPrimitives.ReadSingleLittleEndian(source: element),
                y: BinaryPrimitives.ReadSingleLittleEndian(source: element[4..]));
        }

        return true;
    }

    private static float LegacyMultiply(
        float value,
        float scale)
    {
        return value == 0.0f || scale == 0.0f
            ? 0.0f
            : value * scale;
    }

    private static float Snorm16(
        short value)
    {
        return Math.Max(
            val1: -1.0f,
            val2: value / 32767.0f);
    }

    public static void VerifyContract()
    {
        Span<byte> header = stackalloc byte[HeaderBytes];

        header.Clear();

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: header[4..],
            value: (256U << 7) | (16U << 3) | 6U);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: header[0x0C..],
            value: (512U << 7) | (4U << 3) | 8U);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: header[0x7C..],
            value: 2.0f);

        if (!TryReadStream(
                header: header,
                stream: 0,
                result: out var position)
            || position
            != new MeshVertexStream(
                HeaderOffset: 4,
                Format: 6,
                Stride: 16,
                BaseOffset: 256,
                ElementBytes: 4)
            || !position.TryGetExtent(
                maximumReference: 10909,
                end: out var end)
            || end != 174804
            || position.TryGetExtent(
                maximumReference: 65536,
                end: out var _)
            || !TryReadStream(
                header: header,
                stream: 2,
                result: out var uv)
            || uv
            != new MeshVertexStream(
                HeaderOffset: 12,
                Format: 8,
                Stride: 4,
                BaseOffset: 512,
                ElementBytes: 4)
            || TryReadStream(
                header: header[..^1],
                stream: 0,
                result: out var _)
            || TryReadStream(
                header: header,
                stream: 8,
                result: out var _))
        {
            throw new InvalidOperationException(message: "Mesh vertex stream address contract failed.");
        }

        Span<byte> element = stackalloc byte[8];

        BinaryPrimitives.WriteInt16LittleEndian(
            destination: element,
            value: short.MinValue);

        BinaryPrimitives.WriteInt16LittleEndian(
            destination: element[2..],
            value: short.MaxValue);

        if (!TryDecodeUv(
                element: element,
                format: 8,
                scale: ReadUvScale(header: header),
                value: out var decoded)
            || decoded
            != new Vector2(
                x: -2,
                y: 2))
        {
            throw new InvalidOperationException(message: "Mesh packed UV contract failed.");
        }

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: element,
            value: 0.25f);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: element[4..],
            value: -0.5f);

        if (!TryDecodeUv(
                element: element,
                format: 2,
                scale: 2,
                value: out decoded)
            || decoded
            != new Vector2(
                x: 0.25f,
                y: -0.5f)
            || TryDecodeUv(
                element: element[..3],
                format: 8,
                scale: 1,
                value: out var _))
        {
            throw new InvalidOperationException(message: "Mesh raw UV contract failed.");
        }
    }
}
