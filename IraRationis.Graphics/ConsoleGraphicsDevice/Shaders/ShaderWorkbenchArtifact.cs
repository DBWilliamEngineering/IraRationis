// SPDX-License-Identifier: GPL-3.0-or-later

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

    internal static byte[]? Read(string path, ReadOnlySpan<byte> key, ReadOnlySpan<byte> magic, int limit)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

            if (stream.Length <= HeaderBytes || stream.Length > HeaderBytes + (long)limit)
            {
                return null;
            }

            Span<byte> header = stackalloc byte[HeaderBytes];
            stream.ReadExactly(header);
            var length = BinaryPrimitives.ReadInt32LittleEndian(header[72..]);

            if (!header[..8].SequenceEqual(magic) || !header.Slice(8, 32).SequenceEqual(key) ||
                length <= 0 || length > limit || stream.Length != HeaderBytes + (long)length)
            {
                return null;
            }

            var payload = new byte[length];
            stream.ReadExactly(payload);

            return SHA256.HashData(payload).AsSpan().SequenceEqual(header.Slice(40, 32)) ? payload : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    internal static void Write(string directory, string path, ReadOnlySpan<byte> key, ReadOnlySpan<byte> magic,
        byte[] payload, int limit, long byteLimit = ByteLimit)
    {
        if (payload.Length == 0 || payload.Length > limit || key.Length != 32 || magic.Length != 8)
        {
            return;
        }

        string? temporary = null;

        try
        {
            Directory.CreateDirectory(directory);
            using var lease = new FileStream(Path.Combine(directory, "write.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            var extension = Path.GetExtension(path);
            var files = new List<FileInfo>();
            long bytes = 0;

            foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*" + extension))
            {
                if (file.Name.Length != 64 + extension.Length || (file.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    !IsDigest(file.Name.AsSpan(0, 64)))
                {
                    continue;
                }

                files.Add(file);
                bytes += file.Length;
            }

            files.Sort(static (left, right) => left.LastWriteTimeUtc.CompareTo(right.LastWriteTimeUtc));
            var count = files.Count;

            foreach (var file in files)
            {
                if (count < EntryLimit && bytes <= byteLimit - HeaderBytes - payload.Length)
                {
                    break;
                }

                var size = file.Length;
                file.Delete();
                count--;
                bytes -= size;
            }

            if (count >= EntryLimit || bytes > byteLimit - HeaderBytes - payload.Length)
            {
                return;
            }

            temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            Span<byte> header = stackalloc byte[HeaderBytes];
            magic.CopyTo(header);
            key.CopyTo(header[8..]);
            SHA256.HashData(payload, header.Slice(40, 32));
            BinaryPrimitives.WriteInt32LittleEndian(header[72..], payload.Length);

            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(header);
                stream.Write(payload);
                stream.Flush(true);
            }

            File.Move(temporary, path, true);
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
                    File.Delete(temporary);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                                      or SecurityException)
                {
                    // Best effort cleanup only.
                }
            }
        }
    }

    internal static void VerifyContracts()
    {
        var directory = Directory.CreateTempSubdirectory("irx-cache-contract-");

        try
        {
            var key = SHA256.HashData("fixture"u8);
            var other = SHA256.HashData("other"u8);
            var path = Path.Combine(directory.FullName, Convert.ToHexString(key) + ".irxsrc");
            byte[] payload = [1, 2, 3, 4];
            Write(directory.FullName, path, key, "IRXSRC01"u8, payload, 1024);

            if (Read(path, key, "IRXSRC01"u8, 1024) is not { } first || !first.AsSpan().SequenceEqual(payload) ||
                Read(path, other, "IRXSRC01"u8, 1024) is not null || Read(path, key, "IRXPSO01"u8, 1024) is not null)
            {
                throw new InvalidOperationException("Artifact cache key/version/roundtrip contract failed.");
            }

            var corrupt = File.ReadAllBytes(path);
            corrupt[^1] ^= 1;
            File.WriteAllBytes(path, corrupt);

            if (Read(path, key, "IRXSRC01"u8, 1024) is not null)
            {
                throw new InvalidOperationException("Artifact cache accepted corrupt data.");
            }

            Write(directory.FullName, path, key, "IRXSRC01"u8, payload, 1024);

            if (Read(path, key, "IRXSRC01"u8, 1024) is not { } repaired || !repaired.AsSpan().SequenceEqual(payload))
            {
                throw new InvalidOperationException("Artifact cache replacement failed.");
            }

            File.WriteAllBytes(path, [1, 2, 3]);

            if (Read(path, key, "IRXSRC01"u8, 1024) is not null)
            {
                throw new InvalidOperationException("Artifact cache accepted truncated data.");
            }

            Console.WriteLine(
                "[shader-cache-test] artifact roundtrip, version/key isolation, corruption, repair, truncation passed.");
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private static bool IsDigest(ReadOnlySpan<char> text)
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
