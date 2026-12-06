// /*
//  * @file HostMediaShaderCache.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Media\HostMediaShaderCache.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using IraRationis.Graphics.Media.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    // CPU bytecode only: no device pointers, root signatures, PSOs or guest shader
    // containers. The compiler profile and options are fixed by this host path.
    private const int MaximumHostMediaShaderEntries = 32;

    private const int MaximumHostMediaShaderBytes = 8 * 1024 * 1024;

    private const int MaximumHostMediaSourceCharacters = 64 * 1024;

    private static readonly Lock HostMediaShaderCacheGate = new();

    private static readonly Dictionary<string, HostMediaShaderEntry> HostMediaShaderEntries =
        new(comparer: StringComparer.Ordinal);
    private static readonly bool HostMediaShaderCacheEnabled =
        Environment.GetEnvironmentVariable(variable: "IRX_HOST_MEDIA_SHADER_CACHE") != "0";

    private static long _hostMediaShaderUse;

    private static int _hostMediaShaderBytes;

    private static byte[] CompileHostMediaShader(
        string source,
        TextWriter report)
    {
        if (!HostMediaShaderCacheEnabled || source.Length > MaximumHostMediaSourceCharacters)
        {
            return CompileUncachedHostMediaShader(
                source: source,
                report: report);
        }

        var entry = (HostMediaShaderEntry?)null;
        var hit = false;

        lock (HostMediaShaderCacheGate)
        {
            if (HostMediaShaderEntries.TryGetValue(
                    key: source,
                    value: out entry))
            {
                hit = true;

                entry.LastUse = ++_hostMediaShaderUse;
            }
            else
            {
                // Never evict an in-flight compilation. If every entry is pending,
                // fall back to independent compilation rather than wait under the lock.
                while (HostMediaShaderEntries.Count >= MaximumHostMediaShaderEntries
                       && EvictHostMediaShader(excluded: null))
                {
                }

                if (HostMediaShaderEntries.Count < MaximumHostMediaShaderEntries)
                {
                    entry = new HostMediaShaderEntry(
                        source: source,
                        report: report,
                        lastUse: ++_hostMediaShaderUse);

                    HostMediaShaderEntries.Add(
                        key: source,
                        value: entry);
                }
            }
        }

        if (entry is null)
        {
            return CompileUncachedHostMediaShader(
                source: source,
                report: report);
        }

        // Lazy provides single-flight compilation for identical source. The cache
        // lock is deliberately not held during compilation, reporting or waiting.
        byte[] bytes;

        try
        {
            bytes = entry.Bytecode.Value;
        }
        catch
        {
            lock (HostMediaShaderCacheGate)
            {
                if (HostMediaShaderEntries.TryGetValue(
                        key: source,
                        value: out var current)
                    && ReferenceEquals(
                        objA: current,
                        objB: entry))
                {
                    HostMediaShaderEntries.Remove(key: source);
                }
            }

            throw;
        }

        lock (HostMediaShaderCacheGate)
        {
            if (HostMediaShaderEntries.TryGetValue(
                    key: source,
                    value: out var current)
                && ReferenceEquals(
                    objA: current,
                    objB: entry))
            {
                entry.LastUse = ++_hostMediaShaderUse;

                if (!entry.Accounted)
                {
                    // Account exactly once even if multiple waiters observed the result.
                    while (bytes.Length <= MaximumHostMediaShaderBytes
                           && _hostMediaShaderBytes > MaximumHostMediaShaderBytes - bytes.Length
                           && EvictHostMediaShader(excluded: entry))
                    {
                    }

                    if (bytes.Length > MaximumHostMediaShaderBytes
                        || _hostMediaShaderBytes > MaximumHostMediaShaderBytes - bytes.Length)
                    {
                        // An oversized artifact can still be used by its caller, but
                        // is not retained in the cache.
                        HostMediaShaderEntries.Remove(key: source);
                    }
                    else
                    {
                        entry.Accounted = true;

                        entry.Size = bytes.Length;

                        _hostMediaShaderBytes += entry.Size;
                    }
                }
            }
        }

        // The caller only pins this array for synchronous PSO creation. No code may
        // mutate it. Eviction removes a managed reference, not a live GPU object.
        if (hit)
        {
            report.WriteLine(value: $"[media] IRX-R47: host shader cache reused; bytes={bytes.Length}.");
        }

        return bytes;
    }

    // Called with HostMediaShaderCacheGate held. Only already-accounted entries are eligible.
    private static bool EvictHostMediaShader(
        HostMediaShaderEntry? excluded)
    {
        var oldestKey = (string?)null;
        var oldestUse = long.MaxValue;

        foreach (var pair in HostMediaShaderEntries)
        {
            var candidate = pair.Value;

            if (candidate.Accounted
                && !ReferenceEquals(
                    objA: candidate,
                    objB: excluded)
                && candidate.LastUse < oldestUse)
            {
                oldestKey = pair.Key;

                oldestUse = candidate.LastUse;
            }
        }

        if (oldestKey is null)
        {
            return false;
        }

        var entry = HostMediaShaderEntries[key: oldestKey];

        HostMediaShaderEntries.Remove(key: oldestKey);

        _hostMediaShaderBytes -= entry.Size;

        return true;
    }

    internal static byte[] CompileUncachedHostMediaShader(
        string source,
        TextWriter report)
    {
        return CompileHostShaderCore(
                source: source,
                profile: "cs_5_1",
                report: report)
            ?? throw new InvalidOperationException(message: "R42 conversion shader compilation failed.");
    }
}
