// /*
//  * @file DirectStoragePayload.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Storage\DirectStoragePayload.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.IO.Compression;

namespace IraRationis.HLE.Storage;

internal static class DirectStoragePayload
{
    internal static bool IsRawLengthValid(
        int source,
        int destination,
        bool strict)
    {
        return source >= 0 && destination >= source && (!strict || source == destination);
    }

    // Length validation is distinct from proving a complete compressed stream.
    // ZLibStream owns the decompressor and performs its normal format checks.
    internal static bool TryInflate(
        byte[] source,
        Span<byte> destination,
        bool strict,
        out int written)
    {
        return TryInflate(
            source: new ArraySegment<byte>(array: source),
            destination: destination,
            strict: strict,
            written: out written);
    }

    internal static bool TryInflate(
        ArraySegment<byte> source,
        Span<byte> destination,
        bool strict,
        out int written)
    {
        written = 0;

        try
        {
            using var input = new MemoryStream(
                buffer: source.Array!,
                index: source.Offset,
                count: source.Count,
                writable: false);

            using var inflater = new ZLibStream(
                stream: input,
                mode: CompressionMode.Decompress);

            while (written < destination.Length)
            {
                var read = inflater.Read(buffer: destination[written..]);

                if (read == 0)
                {
                    break;
                }

                written += read;
            }

            if (inflater.ReadByte() != -1)
            {
                return false;
            }

            return !strict || written == destination.Length;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }
}
