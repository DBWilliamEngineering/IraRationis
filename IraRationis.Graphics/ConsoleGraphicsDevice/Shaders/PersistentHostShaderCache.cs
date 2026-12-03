// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Diagnostics;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    // Only locally generated host bytecode. This directory is a trusted per-user
    // cache, not a boundary for accepting untrusted shader binaries.
    private const int MaximumPersistentShaderEntryBytes = 16 * 1024 * 1024;
    private const long MaximumPersistentShaderBytes = 32L << 20; // Per digest shard; 256 shards.
    private const int MaximumPersistentShaderEntries = 256;
    private const int PersistentShaderHeaderBytes = 76;

    private static readonly Lazy<byte[]?> HostShaderCompilerIdentity = new(ReadCompilerIdentity);

    private static bool PersistentShaderCacheEnabled
    {
        get
        {
            return Environment.GetEnvironmentVariable("IRX_HOST_SHADER_DISK_CACHE") != "0";
        }
    }

    private static byte[]? CompilePersistentShader(string source, string profile, TextWriter report,
        bool requirePersistence = false)
    {
        if (!requirePersistence)
        {
            CaptureHostShaderRequest(source, profile, report);
        }

        if (!PersistentShaderCacheEnabled || !OperatingSystem.IsWindows() || source.Length > 1024 * 1024 ||
            HostShaderCompilerIdentity.Value is not { } compiler)
        {
            return requirePersistence ? null : CompileShaderUncached(source, profile, report);
        }

        var directory = Environment.GetEnvironmentVariable("IRX_HOST_SHADER_CACHE_DIR");

        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = WorkbenchCacheDirectory("host-shaders-v1");
        }

        // Version, entry point, flags, profile, compiler binary and exact compiler input.
        // The schema must change if any compilation contract changes.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        hash.AppendData("IRX-host-dxbc-v1\0main\0flags=00008800,00000000\0"u8);
        hash.AppendData(compiler);
        hash.AppendData(Encoding.ASCII.GetBytes(profile + "\0"));
        hash.AppendData(Encoding.UTF8.GetBytes(source));

        var key = hash.GetHashAndReset();
        var digest = Convert.ToHexString(key);
        var legacyPath = Path.Combine(directory, digest + ".irxbc");
        directory = Path.Combine(directory, digest[..2]);
        var path = Path.Combine(directory, digest + ".irxbc");
        byte[]? cached;

        using (var lookup = ShaderWork.Begin("DXBC-cache-lookup", digest, profile))
        {
            cached = ReadBytecode(path, key) ?? ReadBytecode(legacyPath, key);
            lookup?.Complete();
        }

        using (var decision = ShaderWork.Begin(cached is not null ? "DXBC-cache-hit" :
                   File.Exists(path) || File.Exists(legacyPath) ? "DXBC-cache-invalid" : "DXBC-cache-miss", digest,
                   profile))
        {
            decision?.Complete();
        }

        if (cached is not null)
        {
            TraceGraphicsSuccess($"[graphics] IRX-R64-DISK: hit; profile={profile}; bytes={cached.Length}.");

            return cached;
        }

        var bytes = CompileShaderUncached(source, profile, report);

        if (bytes is not null && bytes.Length <= MaximumPersistentShaderEntryBytes)
        {
            lock (ShaderCacheShardLocks[key[0]])
            {
                if (StoreBytecode(directory, path, key, bytes))
                {
                    TraceGraphicsSuccess($"[graphics] IRX-R64-DISK: stored; profile={profile}; bytes={bytes.Length}.");
                }
            }
        }

        // A warm job is only successful when the runtime's own cache reader can reopen its artifact.
        return requirePersistence ? ReadBytecode(path, key) : bytes;
    }

    private static byte[]? ReadCompilerIdentity()
    {
        try
        {
            // The matching D3DCompile import is restricted to System32.
            using var stream = File.OpenRead(Path.Combine(Environment.SystemDirectory, "d3dcompiler_47.dll"));

            return SHA256.HashData(stream);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                              SecurityException)
        {
            return null;
        }
    }

    private static byte[]? ReadBytecode(string path, ReadOnlySpan<byte> key)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete);

            if (stream.Length <= PersistentShaderHeaderBytes
                || stream.Length > PersistentShaderHeaderBytes + MaximumPersistentShaderEntryBytes)
            {
                return null;
            }

            Span<byte> header = stackalloc byte[PersistentShaderHeaderBytes];

            stream.ReadExactly(header);

            var length = BinaryPrimitives.ReadInt32LittleEndian(header[72..]);

            if (!header[..8].SequenceEqual("IRXBC001"u8) || !header.Slice(8, 32).SequenceEqual(key) ||
                length <= 0 || length > MaximumPersistentShaderEntryBytes
                || stream.Length != PersistentShaderHeaderBytes + (long)length)
            {
                return null;
            }

            var bytes = new byte[length];

            stream.ReadExactly(bytes);

            if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(header.Slice(40, 32)) || bytes.Length < 32 ||
                BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(24, 4)) != (uint)bytes.Length)
            {
                return null;
            }

            var container = ShaderContainer.Parse(bytes);

            return container.Part("SHEX") is not null || container.Part("SHDR") is not null ? bytes : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                              InvalidDataException or ArgumentException or OverflowException or
                                              SecurityException)
        {
            return null;
        }
    }

    private static bool StoreBytecode(string directory, string path, ReadOnlySpan<byte> key, byte[] bytes)
    {
        string? temporary = null;

        try
        {
            _ = Directory.CreateDirectory(directory);

            // Exclusive lock across cooperating processes. Contention or disk errors
            // simply skip persistence; never block native execution waiting for cache I/O.
            using var lease = new FileStream(Path.Combine(directory, "write.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);

            var entries = new List<FileInfo>();
            var total = 0L;

            foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*.irxbc"))
            {
                if (file.Name.Length != 70 || !IsHexDigit(file.Name.AsSpan(0, 64)) ||
                    (file.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                entries.Add(file);
                total += file.Length;
            }

            // Oldest writes first. This is bounded FIFO-style eviction, not a disk LRU.
            entries.Sort(static (left, right) => left.LastWriteTimeUtc.CompareTo(right.LastWriteTimeUtc));

            var charge = PersistentShaderHeaderBytes + (long)bytes.Length;
            var count = entries.Count;

            foreach (var entry in entries)
            {
                if (count < MaximumPersistentShaderEntries && total <= MaximumPersistentShaderBytes - charge)
                {
                    break;
                }

                var length = entry.Length;

                entry.Delete();

                total -= length;
                count--;
            }

            if (count >= MaximumPersistentShaderEntries || total > MaximumPersistentShaderBytes - charge)
            {
                return false;
            }

            temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");

            Span<byte> header = stackalloc byte[PersistentShaderHeaderBytes];

            "IRXBC001"u8.CopyTo(header);
            key.CopyTo(header[8..]);
            SHA256.HashData(bytes, header.Slice(40, 32));
            BinaryPrimitives.WriteInt32LittleEndian(header[72..], bytes.Length);

            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(header);
                stream.Write(bytes);
                stream.Flush(true);
            }

            File.Move(temporary, path, true);

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                              ArgumentException or SecurityException)
        {
            return false;
        }
        finally
        {
            if (temporary is not null)
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                                      SecurityException)
                {
                    // Best-effort temporary-file cleanup.
                }
            }
        }
    }

    private static bool IsHexDigit(ReadOnlySpan<char> text)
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
