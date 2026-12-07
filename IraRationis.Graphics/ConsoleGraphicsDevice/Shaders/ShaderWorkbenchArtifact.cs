// /*
//  * @file ShaderWorkbenchArtifact.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\ShaderWorkbenchArtifact.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Buffers.Binary;
using System.Security;
using System.Security.Cryptography;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

// Local trusted cache only. No guest executable code or external pipeline blobs admitted.
internal static class ShaderWorkbenchArtifact
{
    private const int HeaderBytes = 76;

    private const int EntryLimit = 128;

    private const long ByteLimit = 256L << 20;

    internal static byte[]? Read(
        string path,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> magic,
        int limit)
    {
        try
        {
            using var stream = new FileStream(
                path: path,
                mode: FileMode.Open,
                access: FileAccess.Read,
                share: FileShare.Read | FileShare.Delete);

            if (stream.Length <= HeaderBytes || stream.Length > HeaderBytes + (long)limit)
            {
                return null;
            }

            Span<byte> header = stackalloc byte[HeaderBytes];
            stream.ReadExactly(buffer: header);
            var length = BinaryPrimitives.ReadInt32LittleEndian(source: header[72..]);

            if (!header[..8]
                    .SequenceEqual(other: magic)
                || !header
                    .Slice(
                        start: 8,
                        length: 32)
                    .SequenceEqual(other: key)
                || length <= 0
                || length > limit
                || stream.Length != HeaderBytes + (long)length)
            {
                return null;
            }

            var payload = new byte[length];
            stream.ReadExactly(buffer: payload);

            return SHA256
                .HashData(source: payload)
                .AsSpan()
                .SequenceEqual(
                    other: header.Slice(
                        start: 40,
                        length: 32))
                ? payload
                : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    internal static void Write(
        string directory,
        string path,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> magic,
        byte[] payload,
        int limit,
        long byteLimit = ByteLimit,
        int entryLimit = EntryLimit)
    {
        if (payload.Length == 0 || payload.Length > limit || key.Length != 32 || magic.Length != 8)
        {
            return;
        }

        string? temporary = null;

        try
        {
            Directory.CreateDirectory(path: directory);

            using var lease = new FileStream(
                path: Path.Combine(
                    path1: directory,
                    path2: "write.lock"),
                mode: FileMode.OpenOrCreate,
                access: FileAccess.ReadWrite,
                share: FileShare.None);

            var extension = Path.GetExtension(path: path);
            var files = new List<FileInfo>();
            long bytes = 0;

            foreach (var file in new DirectoryInfo(path: directory).EnumerateFiles(searchPattern: "*" + extension))
            {
                if (file.Name.Length != 64 + extension.Length
                    || (file.Attributes & FileAttributes.ReparsePoint) != 0
                    || !IsDigest(
                        text: file.Name.AsSpan(
                            start: 0,
                            length: 64)))
                {
                    continue;
                }

                files.Add(item: file);
                bytes += file.Length;
            }

            files.Sort(
                comparison: static (left, right) => left.LastWriteTimeUtc.CompareTo(value: right.LastWriteTimeUtc));

            var count = files.Count;

            foreach (var file in files)
            {
                if (count < entryLimit && bytes <= byteLimit - HeaderBytes - payload.Length)
                {
                    break;
                }

                var size = file.Length;
                file.Delete();
                count--;
                bytes -= size;
            }

            if (count >= entryLimit || bytes > byteLimit - HeaderBytes - payload.Length)
            {
                return;
            }

            temporary = Path.Combine(
                path1: directory,
                path2: Guid
                    .NewGuid()
                    .ToString(format: "N")
                + ".tmp");

            Span<byte> header = stackalloc byte[HeaderBytes];

            magic.CopyTo(destination: header);
            key.CopyTo(destination: header[8..]);

            SHA256.HashData(
                source: payload,
                destination: header.Slice(
                    start: 40,
                    length: 32));

            BinaryPrimitives.WriteInt32LittleEndian(
                destination: header[72..],
                value: payload.Length);

            using (var stream = new FileStream(
                       path: temporary,
                       mode: FileMode.CreateNew,
                       access: FileAccess.Write,
                       share: FileShare.None))
            {
                stream.Write(buffer: header);
                stream.Write(buffer: payload);
                stream.Flush(flushToDisk: true);
            }

            File.Move(
                sourceFileName: temporary,
                destFileName: path,
                overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            // Persistence is optional and may race with other processes; a valid PSO remains valid.
        }
        finally
        {
            if (temporary is not null)
            {
                try
                {
                    File.Delete(path: temporary);
                }
                catch (Exception exception) when (exception is IOException
                                                      or UnauthorizedAccessException
                                                      or SecurityException)
                {
                    // Best effort cleanup only.
                }
            }
        }
    }

    internal static void VerifyContracts()
    {
        var directory = Directory.CreateTempSubdirectory(prefix: "irx-cache-contract-");

        try
        {
            var key = SHA256.HashData(source: "fixture"u8);
            var other = SHA256.HashData(source: "other"u8);

            var path = Path.Combine(
                path1: directory.FullName,
                path2: Convert.ToHexString(inArray: key) + ".irxsrc");

            byte[] payload = [1, 2, 3, 4];

            Write(
                directory: directory.FullName,
                path: path,
                key: key,
                magic: "IRXSRC01"u8,
                payload: payload,
                limit: 1024);

            if (Read(
                    path: path,
                    key: key,
                    magic: "IRXSRC01"u8,
                    limit: 1024) is not { } first
                || !first
                    .AsSpan()
                    .SequenceEqual(other: payload)
                || Read(
                    path: path,
                    key: other,
                    magic: "IRXSRC01"u8,
                    limit: 1024) is not null
                || Read(
                    path: path,
                    key: key,
                    magic: "IRXPSO01"u8,
                    limit: 1024) is not null)
            {
                throw new InvalidOperationException(message: "Artifact cache key/version/roundtrip contract failed.");
            }

            var corrupt = File.ReadAllBytes(path: path);

            corrupt[^1] ^= 1;

            File.WriteAllBytes(
                path: path,
                bytes: corrupt);

            if (Read(
                    path: path,
                    key: key,
                    magic: "IRXSRC01"u8,
                    limit: 1024) is not null)
            {
                throw new InvalidOperationException(message: "Artifact cache accepted corrupt data.");
            }

            Write(
                directory: directory.FullName,
                path: path,
                key: key,
                magic: "IRXSRC01"u8,
                payload: payload,
                limit: 1024);

            if (Read(
                    path: path,
                    key: key,
                    magic: "IRXSRC01"u8,
                    limit: 1024) is not { } repaired
                || !repaired
                    .AsSpan()
                    .SequenceEqual(other: payload))
            {
                throw new InvalidOperationException(message: "Artifact cache replacement failed.");
            }

            File.WriteAllBytes(
                path: path,
                bytes: [1, 2, 3]);

            if (Read(
                    path: path,
                    key: key,
                    magic: "IRXSRC01"u8,
                    limit: 1024) is not null)
            {
                throw new InvalidOperationException(message: "Artifact cache accepted truncated data.");
            }

            Console.WriteLine(
                value:
                "[shader-cache-test] artifact roundtrip, version/key isolation, corruption, repair, truncation passed.");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static bool IsDigest(
        ReadOnlySpan<char> text)
    {
        foreach (var character in text)
        {
            if (character is not (>= '0' and <= '9' or >= 'A' and <= 'F'))
            {
                return false;
            }
        }

        return true;
    }
}
