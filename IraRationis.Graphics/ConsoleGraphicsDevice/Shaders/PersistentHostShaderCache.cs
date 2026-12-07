// /*
//  * @file PersistentHostShaderCache.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\PersistentHostShaderCache.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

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

    private const int MaximumPersistentShaderEntries = 512;

    private const int PersistentShaderHeaderBytes = 76;

    private static readonly Lazy<byte[]?> HostShaderCompilerIdentity = new(valueFactory: ReadCompilerIdentity);

    private static bool PersistentShaderCacheEnabled
    {
        get
        {
            return Environment.GetEnvironmentVariable(variable: "IRX_HOST_SHADER_DISK_CACHE") != "0";
        }
    }

    private static byte[]? CompilePersistentShader(
        string source,
        string profile,
        TextWriter report,
        bool requirePersistence = false)
    {
        if (!requirePersistence)
        {
            CaptureHostShaderRequest(
                source: source,
                profile: profile,
                report: report);
        }

        if (!PersistentShaderCacheEnabled
            || !OperatingSystem.IsWindows()
            || source.Length > 1024 * 1024
            || HostShaderCompilerIdentity.Value is not { } compiler)
        {
            if (IsNativeWarmupRequired)
            {
                Environment.FailFast(
                    message: "[graphics] IRX-PRELAUNCH: persistent host shader cache unavailable in strict mode.");
            }

            return requirePersistence
                ? null
                : CompileShaderUncached(
                    source: source,
                    profile: profile,
                    report: report);
        }

        var directory = Environment.GetEnvironmentVariable(variable: "IRX_HOST_SHADER_CACHE_DIR");

        if (string.IsNullOrWhiteSpace(value: directory))
        {
            directory = WorkbenchCacheDirectory(layer: "host-shaders-v1");
        }

        // Version, entry point, flags, profile, compiler binary and exact compiler input.
        // The schema must change if any compilation contract changes.
        using var hash = IncrementalHash.CreateHash(hashAlgorithm: HashAlgorithmName.SHA256);

        hash.AppendData(data: "IRX-host-dxbc-v1\0main\0flags=00008800,00000000\0"u8);
        hash.AppendData(data: compiler);
        hash.AppendData(data: Encoding.ASCII.GetBytes(s: profile + "\0"));
        hash.AppendData(data: Encoding.UTF8.GetBytes(s: source));

        var key = hash.GetHashAndReset();
        var digest = Convert.ToHexString(inArray: key);

        var legacyPath = Path.Combine(
            path1: directory,
            path2: digest + ".irxbc");

        directory = Path.Combine(
            path1: directory,
            path2: digest[..2]);

        var path = Path.Combine(
            path1: directory,
            path2: digest + ".irxbc");

        byte[]? cached;

        using (var lookup = ShaderWork.Begin(
                   operation: "DXBC-cache-lookup",
                   identity: digest,
                   profile: profile))
        {
            cached = ReadBytecode(
                    path: path,
                    key: key)
                ?? ReadBytecode(
                    path: legacyPath,
                    key: key);

            lookup?.Complete();
        }

        using (var decision = ShaderWork.Begin(
                   operation: cached is not null
                       ? "DXBC-cache-hit"
                       : File.Exists(path: path) || File.Exists(path: legacyPath)
                           ? "DXBC-cache-invalid"
                           : "DXBC-cache-miss",
                   identity: digest,
                   profile: profile))
        {
            decision?.Complete();
        }

        if (cached is not null)
        {
            TraceGraphicsSuccess(message: $"[graphics] IRX-R64-DISK: hit; profile={profile}; bytes={cached.Length}.");

            return cached;
        }

        // Serialize cold requests in a bounded digest shard. Recheck after
        // admission so identical production HLSL cannot compile twice concurrently.
        lock (ShaderCacheShardLocks[key[0]])
        {
            cached = ReadBytecode(
                    path: path,
                    key: key)
                ?? ReadBytecode(
                    path: legacyPath,
                    key: key);

            if (cached is not null)
            {
                return cached;
            }

            if (IsNativeWarmupRequired)
            {
                Environment.FailFast(
                    message: $"[graphics] IRX-PRELAUNCH: cold host shader refused: {digest}; profile={profile}.");
            }

            var bytes = CompileShaderUncached(
                source: source,
                profile: profile,
                report: report);

            if (bytes is not null
                && bytes.Length <= MaximumPersistentShaderEntryBytes
                && StoreBytecode(
                    directory: directory,
                    path: path,
                    key: key,
                    bytes: bytes))
            {
                TraceGraphicsSuccess(
                    message: $"[graphics] IRX-R64-DISK: stored; profile={profile}; bytes={bytes.Length}.");
            }

            // Only report a warm success when the runtime's own reader reopens it.
            return requirePersistence
                ? ReadBytecode(
                    path: path,
                    key: key)
                : bytes;
        }
    }

    private static byte[]? ReadCompilerIdentity()
    {
        try
        {
            // The matching D3DCompile import is restricted to System32.
            using var stream = File.OpenRead(
                path: Path.Combine(
                    path1: Environment.SystemDirectory,
                    path2: "d3dcompiler_47.dll"));

            return SHA256.HashData(source: stream);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    private static byte[]? ReadBytecode(
        string path,
        ReadOnlySpan<byte> key)
    {
        try
        {
            using var stream = new FileStream(
                path: path,
                mode: FileMode.Open,
                access: FileAccess.Read,
                share: FileShare.Read | FileShare.Delete);

            if (stream.Length <= PersistentShaderHeaderBytes
                || stream.Length > PersistentShaderHeaderBytes + MaximumPersistentShaderEntryBytes)
            {
                return null;
            }

            Span<byte> header = stackalloc byte[PersistentShaderHeaderBytes];

            stream.ReadExactly(buffer: header);

            var length = BinaryPrimitives.ReadInt32LittleEndian(source: header[72..]);

            if (!header[..8]
                    .SequenceEqual(other: "IRXBC001"u8)
                || !header
                    .Slice(
                        start: 8,
                        length: 32)
                    .SequenceEqual(other: key)
                || length <= 0
                || length > MaximumPersistentShaderEntryBytes
                || stream.Length != PersistentShaderHeaderBytes + (long)length)
            {
                return null;
            }

            var bytes = new byte[length];

            stream.ReadExactly(buffer: bytes);

            if (!SHA256
                    .HashData(source: bytes)
                    .AsSpan()
                    .SequenceEqual(
                        other: header.Slice(
                            start: 40,
                            length: 32))
                || bytes.Length < 32
                || BinaryPrimitives.ReadUInt32LittleEndian(
                    source: bytes.AsSpan(
                        start: 24,
                        length: 4))
                != (uint)bytes.Length)
            {
                return null;
            }

            var container = ShaderContainer.Parse(memory: bytes);

            return container.Part(fourCc: "SHEX") is not null || container.Part(fourCc: "SHDR") is not null
                ? bytes
                : null;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidDataException
                                              or ArgumentException
                                              or OverflowException
                                              or SecurityException)
        {
            return null;
        }
    }

    private static bool StoreBytecode(
        string directory,
        string path,
        ReadOnlySpan<byte> key,
        byte[] bytes)
    {
        string? temporary = null;

        try
        {
            _ = Directory.CreateDirectory(path: directory);

            // Exclusive lock across cooperating processes. Contention or disk errors
            // simply skip persistence; never block native execution waiting for cache I/O.
            using var lease = new FileStream(
                path: Path.Combine(
                    path1: directory,
                    path2: "write.lock"),
                mode: FileMode.OpenOrCreate,
                access: FileAccess.ReadWrite,
                share: FileShare.None);

            var entries = new List<FileInfo>();
            var total = 0L;

            foreach (var file in new DirectoryInfo(path: directory).EnumerateFiles(searchPattern: "*.irxbc"))
            {
                if (file.Name.Length != 70
                    || !IsHexDigit(
                        text: file.Name.AsSpan(
                            start: 0,
                            length: 64))
                    || (file.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                entries.Add(item: file);
                total += file.Length;
            }

            // Oldest writes first. This is bounded FIFO-style eviction, not a disk LRU.
            entries.Sort(
                comparison: static (left, right) => left.LastWriteTimeUtc.CompareTo(value: right.LastWriteTimeUtc));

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

            temporary = Path.Combine(
                path1: directory,
                path2: Guid
                    .NewGuid()
                    .ToString(format: "N")
                + ".tmp");

            Span<byte> header = stackalloc byte[PersistentShaderHeaderBytes];

            "IRXBC001"u8.CopyTo(destination: header);
            key.CopyTo(destination: header[8..]);

            SHA256.HashData(
                source: bytes,
                destination: header.Slice(
                    start: 40,
                    length: 32));

            BinaryPrimitives.WriteInt32LittleEndian(
                destination: header[72..],
                value: bytes.Length);

            using (var stream = new FileStream(
                       path: temporary,
                       mode: FileMode.CreateNew,
                       access: FileAccess.Write,
                       share: FileShare.None))
            {
                stream.Write(buffer: header);
                stream.Write(buffer: bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(
                sourceFileName: temporary,
                destFileName: path,
                overwrite: true);

            return true;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or ArgumentException
                                              or SecurityException)
        {
            return false;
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
                    // Best-effort temporary-file cleanup.
                }
            }
        }
    }

    private static bool IsHexDigit(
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
