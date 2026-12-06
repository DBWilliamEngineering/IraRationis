// /*
//  * @file Sgd5Record.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Game\Archives\Sgd5Record.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.IO.Compression;
using System.Runtime.InteropServices;

namespace IraRationis.Game.Archives;

public sealed record Sgd5Record(
    int Offset,
    string? Name,
    byte Kind,
    ReadOnlyMemory<byte> Packed,
    int UnpackedSize)
{
    public byte[]? Unpack()
    {
        if (UnpackedSize is < 0 or > 64 << 20)
        {
            return null;
        }

        try
        {
            using var input = MemoryMarshal.TryGetArray(
                    memory: Packed,
                    segment: out var segment)
                && segment.Array != null
                    ? new MemoryStream(
                        buffer: segment.Array,
                        index: segment.Offset,
                        count: segment.Count,
                        writable: false)
                    : new MemoryStream(
                        buffer: Packed.ToArray(),
                        writable: false);

            using var inflater = new DeflateStream(
                stream: input,
                mode: CompressionMode.Decompress);

            var output = new byte[UnpackedSize];
            var count = 0;

            while (count < output.Length)
            {
                var read = inflater.Read(buffer: output.AsSpan(start: count));

                if (read == 0)
                {
                    return null;
                }

                count += read;
            }

            return inflater.ReadByte() != -1
                ? null
                : output;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }
}
