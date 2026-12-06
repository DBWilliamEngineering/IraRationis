// /*
//  * @file ImagePreparation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Images\ImagePreparation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using Blake3;
using IraRationis.Core.Binary;
using IraRationis.Loader.Images.Models;
using IraRationis.PE.Parsing;

namespace IraRationis.Loader.Images;

public static class ImagePreparation
{
    private const int ImportDescriptorSize = 20;

    private const int TlsCallbackOffset = 24;

    private const int DirectoryOffset = 112;

    private const int DirectorySize = 8;

    public static PreparedImage Prepare(
        byte[] original)
    {
        var info = PeImage.Parse(data: original);
        var bytes = (byte[])original.Clone();

        var fileHeader = checked((int)BinaryData.ReadUInt32(
                data: bytes,
                offset: 0x3C)
            + 4);

        var optionalHeader = checked(fileHeader + 20);

        WriteUInt16(
            bytes: bytes,
            offset: fileHeader + 18,
            value: (ushort)(info.Characteristics | 0x2000));

        WriteUInt32(
            bytes: bytes,
            offset: optionalHeader + 16,
            value: 0);

        WriteUInt32(
            bytes: bytes,
            offset: optionalHeader + 64,
            value: 0);

        WriteUInt16(
            bytes: bytes,
            offset: optionalHeader + 70,
            value: (ushort)(info.DllCharacteristics & ~0x0080));

        var importOffset = GetDirectoryOffset(
            bytes: bytes,
            fileHeader: fileHeader,
            optionalHeader: optionalHeader,
            index: 1);

        if (importOffset is { } import)
        {
            var rva = BinaryData.ReadUInt32(
                data: bytes,
                offset: import);

            if (rva != 0)
            {
                var terminator = checked(rva + (uint)info.Imports.Count * ImportDescriptorSize);

                var terminatorOffset = info.RvaToFileOffset(rva: terminator)
                    ?? throw new InvalidDataException(message: "Import terminator is not file-backed.");

                if (BinaryData
                        .Slice(
                            data: bytes,
                            offset: terminatorOffset,
                            size: ImportDescriptorSize)
                        .IndexOfAnyExcept(value: (byte)0)
                    >= 0)
                {
                    throw new InvalidDataException(message: "Import terminator is not empty.");
                }

                WriteUInt32(
                    bytes: bytes,
                    offset: import,
                    value: terminator);

                WriteUInt32(
                    bytes: bytes,
                    offset: import + 4,
                    value: ImportDescriptorSize);
            }
        }

        var boundOffset = GetDirectoryOffset(
            bytes: bytes,
            fileHeader: fileHeader,
            optionalHeader: optionalHeader,
            index: 11);

        if (boundOffset is { } bound)
        {
            bytes
                .AsSpan(
                    start: bound,
                    length: DirectorySize)
                .Clear();
        }

        if (info.Tls is { CallbacksVa: not 0 } tls)
        {
            var offset = info.RvaToFileOffset(rva: tls.DirectoryRva)
                ?? throw new InvalidDataException(message: "TLS directory is not file-backed.");

            var fieldRva = checked(tls.DirectoryRva + TlsCallbackOffset);

            BinaryPrimitives.WriteUInt64LittleEndian(
                destination: bytes.AsSpan(
                    start: checked((int)offset + TlsCallbackOffset),
                    length: 8),
                value: 0);

            ClearTlsRelocation(
                bytes: bytes,
                info: info,
                fieldRva: fieldRva);
        }

        var hash = Hasher.Hash(input: original);

        return new PreparedImage(
            Info: info,
            Bytes: bytes,
            OriginalHash: hash.ToString());
    }

    private static int? GetDirectoryOffset(
        byte[] bytes,
        int fileHeader,
        int optionalHeader,
        int index)
    {
        var optionalSize = BinaryData.ReadUInt16(
            data: bytes,
            offset: fileHeader + 16);

        if (optionalSize < DirectoryOffset)
        {
            return null;
        }

        var count = BinaryData.ReadUInt32(
            data: bytes,
            offset: optionalHeader + 108);

        var relative = checked(DirectoryOffset + index * DirectorySize);

        if ((uint)index >= count || relative > optionalSize - DirectorySize)
        {
            return null;
        }

        return checked(optionalHeader + relative);
    }

    private static void ClearTlsRelocation(
        byte[] bytes,
        PeImage info,
        uint fieldRva)
    {
        var directory = info.Directory(index: 5);
        var start = info.RvaToFileOffset(rva: directory.Rva);

        if (!directory.Present || start is null)
        {
            return;
        }

        var cursor = (long)start.Value;
        var end = cursor + directory.Size;

        BinaryData.Slice(
            data: bytes,
            offset: cursor,
            size: directory.Size);

        while (cursor + 8 <= end)
        {
            var page = BinaryData.ReadUInt32(
                data: bytes,
                offset: cursor);

            var block = BinaryData.ReadUInt32(
                data: bytes,
                offset: cursor + 4);

            if (block < 8 || (block & 1) != 0 || block > end - cursor)
            {
                throw new InvalidDataException(message: "Invalid relocation block size.");
            }

            for (var entry = cursor + 8; entry < cursor + block; entry += 2)
            {
                var value = BinaryData.ReadUInt16(
                    data: bytes,
                    offset: entry);

                if (value >> 12 == 10 && (ulong)page + (uint)(value & 0xFFF) == fieldRva)
                {
                    WriteUInt16(
                        bytes: bytes,
                        offset: checked((int)entry),
                        value: 0);
                }
            }

            cursor += block;
        }
    }

    private static void WriteUInt16(
        byte[] bytes,
        int offset,
        ushort value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(
            destination: bytes.AsSpan(
                start: offset,
                length: 2),
            value: value);
    }

    private static void WriteUInt32(
        byte[] bytes,
        int offset,
        uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes.AsSpan(
                start: offset,
                length: 4),
            value: value);
    }
}
