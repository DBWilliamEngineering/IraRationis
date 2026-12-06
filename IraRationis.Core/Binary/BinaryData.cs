// /*
//  * @file BinaryData.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Core\Binary\BinaryData.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Buffers.Binary;
using System.Text;

namespace IraRationis.Core.Binary;

public static class BinaryData
{
    public static ReadOnlySpan<byte> Slice(
        ReadOnlySpan<byte> data,
        long offset,
        long size)
    {
        if (offset < 0 || size < 0 || offset > data.Length || size > data.Length - offset)
        {
            throw new InvalidDataException(message: "Binary range outside file.");
        }

        return data.Slice(
            start: (int)offset,
            length: (int)size);
    }

    public static ushort ReadUInt16(
        ReadOnlySpan<byte> data,
        long offset)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(
            source: Slice(
                data: data,
                offset: offset,
                size: 2));
    }

    public static uint ReadUInt32(
        ReadOnlySpan<byte> data,
        long offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(
            source: Slice(
                data: data,
                offset: offset,
                size: 4));
    }

    public static ulong ReadUInt64(
        ReadOnlySpan<byte> data,
        long offset)
    {
        return BinaryPrimitives.ReadUInt64LittleEndian(
            source: Slice(
                data: data,
                offset: offset,
                size: 8));
    }

    public static string ReadNullTerminatedString(
        ReadOnlySpan<byte> data)
    {
        var end = data.IndexOf(value: (byte)0);

        return end < 0
            ? throw new InvalidDataException(message: "Unterminated string.")
            : Encoding.UTF8.GetString(bytes: data[..end]);
    }
}
