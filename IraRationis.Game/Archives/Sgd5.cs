// /*
//  * @file Sgd5.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Game\Archives\Sgd5.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Buffers.Binary;
using System.Text;

namespace IraRationis.Game.Archives;

public static class Sgd5
{
    private const int MaxUnpackedSize = 64 << 20;

    private const int RecordSizePrefixBytes = sizeof(uint);

    private const int HeaderBytesFromMarker = 3 * sizeof(uint);

    private const int FullRecordHeaderBytes = RecordSizePrefixBytes + HeaderBytesFromMarker;

    private static readonly byte[] Marker = [0xE7, 0xDC, 0x0D, 0];

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    public static bool IsSgd5(
        ReadOnlySpan<byte> file)
    {
        return file.IndexOf(value: "SGD5"u8) >= 0;
    }

    public static IEnumerable<Sgd5Record> Records(
        ReadOnlyMemory<byte> file)
    {
        var position = 0;

        while (position < file.Length)
        {
            var relative = FindMarker(file: file[position..]);

            if (relative < 0)
            {
                yield break;
            }

            var offset = position + relative;

            var record = ReadRecord(
                file: file,
                offset: offset);

            if (record is not null)
            {
                yield return record;
            }

            position = offset + 4;
        }
    }

    public static byte[]? ReadPayloadAt(
        Stream file,
        int markerOffset,
        int maximumPayloadBytes)
    {
        ArgumentNullException.ThrowIfNull(argument: file);

        if (!file.CanSeek
            || !file.CanRead
            || markerOffset < RecordSizePrefixBytes
            || maximumPayloadBytes is <= 0 or > MaxUnpackedSize
            || markerOffset > file.Length - HeaderBytesFromMarker)
        {
            return null;
        }

        Span<byte> header = stackalloc byte[FullRecordHeaderBytes];
        file.Position = markerOffset - RecordSizePrefixBytes;
        file.ReadExactly(buffer: header);

        if (!TryReadRecordSizes(
                header: header,
                recordBytes: out var recordBytes,
                unpackedBytes: out var unpackedBytes)
            || recordBytes - HeaderBytesFromMarker > maximumPayloadBytes
            || unpackedBytes > maximumPayloadBytes
            || recordBytes - HeaderBytesFromMarker > file.Length - file.Position)
        {
            return null;
        }

        var packed = GC.AllocateUninitializedArray<byte>(length: (int)recordBytes - HeaderBytesFromMarker);
        file.ReadExactly(buffer: packed);

        return new Sgd5Record(
            Offset: markerOffset,
            Name: null,
            Kind: 0,
            Packed: packed,
            UnpackedSize: (int)unpackedBytes).Unpack();
    }

    private static int FindMarker(
        ReadOnlyMemory<byte> file)
    {
        return file.Span.IndexOf(value: Marker);
    }

    private static Sgd5Record? ReadRecord(
        ReadOnlyMemory<byte> file,
        int offset)
    {
        if (offset < 6 || offset > file.Length - 12)
        {
            return null;
        }

        var bytes = file.Span;

        if (!TryReadRecordSizes(
                header: bytes[(offset - RecordSizePrefixBytes)..],
                recordBytes: out var size,
                unpackedBytes: out var unpacked)
            || size > file.Length - offset)
        {
            return null;
        }

        var terminator = offset - 6;

        var name = bytes[index: terminator] == 0
            ? ReadName(
                file: bytes,
                terminator: terminator)
            : null;

        var kind = bytes[index: offset - 5];

        var packed = file.Slice(
            start: offset + 12,
            length: (int)size - 12);

        return new Sgd5Record(
            Offset: offset,
            Name: name,
            Kind: kind,
            Packed: packed,
            UnpackedSize: (int)unpacked);
    }

    private static bool TryReadRecordSizes(
        ReadOnlySpan<byte> header,
        out uint recordBytes,
        out uint unpackedBytes)
    {
        recordBytes = BinaryPrimitives.ReadUInt32LittleEndian(source: header);

        var markerMatches = header
            .Slice(
                start: RecordSizePrefixBytes,
                length: Marker.Length)
            .SequenceEqual(other: Marker);

        var repeatedSize = BinaryPrimitives.ReadUInt32LittleEndian(source: header[(2 * sizeof(uint))..]);
        unpackedBytes = BinaryPrimitives.ReadUInt32LittleEndian(source: header[(3 * sizeof(uint))..]);

        return markerMatches
            && recordBytes == repeatedSize
            && recordBytes >= HeaderBytesFromMarker
            && unpackedBytes <= MaxUnpackedSize;
    }

    private static string? ReadName(
        ReadOnlySpan<byte> file,
        int terminator)
    {
        var start = terminator;

        while (start > 0 && file[index: start - 1] is >= 0x21 and <= 0x7E)
        {
            start--;
        }

        for (var index = Math.Max(
                 val1: 0,
                 val2: start - 1);
             index < terminator;
             index++)
        {
            if (file[index: index] != terminator - index)
            {
                continue;
            }

            try
            {
                return StrictUtf8.GetString(bytes: file[(index + 1)..terminator]);
            }
            catch (DecoderFallbackException)
            {
                return null;
            }
        }

        return null;
    }
}
