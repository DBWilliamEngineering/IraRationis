// /*
//  * @file HostShaderBytecodeCache.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Shaders\HostShaderBytecodeCache.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Shaders.Models;

namespace IraRationis.Graphics.Shaders;

/// <summary>
///     Bounded process-local cache for immutable host compiler bytecode. Entries are
///     keyed by exact source and profile. No guest resource or GPU object is retained.
/// </summary>
internal sealed class HostShaderBytecodeCache
{
    private readonly LinkedList<HostShaderBytecodeCacheEntry> _completed = new();

    private readonly Dictionary<(string Source, string Profile), HostShaderBytecodeCacheEntry> _entries = new();

    private readonly Lock _gate = new();

    private readonly long _maximumBytes;

    private readonly int _maximumEntries;

    private long _bytes;

    internal HostShaderBytecodeCache(
        int maximumEntries,
        long maximumBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: maximumEntries);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: maximumBytes);

        _maximumEntries = maximumEntries;
        _maximumBytes = maximumBytes;
    }

    internal byte[]? GetOrCompile(
        string source,
        string profile,
        Func<byte[]?> compile,
        out bool reused)
    {
        var key = (source, profile);
        var keyBytes = ((long)source.Length + profile.Length) * sizeof(char);

        HostShaderBytecodeCacheEntry? entry = null;

        reused = false;

        lock (_gate)
        {
            if (_entries.TryGetValue(
                    key: key,
                    value: out entry))
            {
                reused = true;

                if (entry.Result is { } cached)
                {
                    Touch(entry: entry);

                    return cached;
                }
            }
            else if (keyBytes <= _maximumBytes)
            {
                while ((_entries.Count >= _maximumEntries || keyBytes > _maximumBytes - _bytes) && EvictOldest())
                {
                }

                if (_entries.Count < _maximumEntries && keyBytes <= _maximumBytes - _bytes)
                {
                    entry = new HostShaderBytecodeCacheEntry(
                        key: key,
                        compile: compile,
                        charge: keyBytes);

                    _entries.Add(
                        key: key,
                        value: entry);

                    _bytes += keyBytes;
                }
            }
        }

        // Pending entries are not eviction candidates. Compilation and waiting
        // remain outside the cache lock, including the bounded bypass path.
        if (entry is null)
        {
            return compile();
        }

        byte[]? result;

        try
        {
            result = entry.Value.Value;
        }
        catch
        {
            lock (_gate)
            {
                RemoveIfCurrent(entry: entry);
            }

            throw;
        }

        lock (_gate)
        {
            if (!_entries.TryGetValue(
                    key: key,
                    value: out var current)
                || !ReferenceEquals(
                    objA: current,
                    objB: entry))
            {
                return result;
            }

            if (result is null)
            {
                RemoveIfCurrent(entry: entry);

                return null;
            }

            if (entry.Result is not null)
            {
                Touch(entry: entry);

                return result;
            }

            // An artifact that cannot fit even in an empty cache must not
            // displace unrelated, usable completed entries.
            if (result.Length > _maximumBytes - entry.Charge)
            {
                RemoveIfCurrent(entry: entry);

                return result;
            }

            while (result.Length > _maximumBytes - _bytes && EvictOldest())
            {
            }

            if (result.Length > _maximumBytes - _bytes)
            {
                RemoveIfCurrent(entry: entry);
            }
            else
            {
                entry.Node = _completed.AddLast(value: entry);
                entry.Charge += result.Length;
                _bytes += result.Length;
                entry.Result = result;
            }
        }

        return result;
    }

    // Only accounted completed entries have a node. The list is ordered from
    // least to most recently used. All list and dictionary access is locked.
    private void Touch(
        HostShaderBytecodeCacheEntry entry)
    {
        var node = entry.Node;

        if (node is null
            || ReferenceEquals(
                objA: node,
                objB: _completed.Last))
        {
            return;
        }

        _completed.Remove(node: node);

        _completed.AddLast(node: node);
    }

    private bool EvictOldest()
    {
        if (_completed.First is not { } oldest)
        {
            return false;
        }

        RemoveIfCurrent(entry: oldest.Value);

        return true;
    }

    private void RemoveIfCurrent(
        HostShaderBytecodeCacheEntry entry)
    {
        if (!_entries.TryGetValue(
                key: entry.Key,
                value: out var current)
            || !ReferenceEquals(
                objA: current,
                objB: entry))
        {
            return;
        }

        _entries.Remove(key: entry.Key);

        if (entry.Node is { } node)
        {
            _completed.Remove(node: node);

            entry.Node = null;
        }

        _bytes -= entry.Charge;
    }

    internal static void Verify()
    {
        var cache = new HostShaderBytecodeCache(
            maximumEntries: 2,
            maximumBytes: 256);

        var calls = 0;
        byte[] expected = [1, 2, 3, 4];

        Parallel.For(
            fromInclusive: 0,
            toExclusive: 16,
            body: index =>
            {
                var actual = cache.GetOrCompile(
                    source: "source",
                    profile: "cs",
                    compile: () =>
                    {
                        Interlocked.Increment(location: ref calls);

                        return expected;
                    },
                    reused: out var _);

                if (!ReferenceEquals(
                        objA: expected,
                        objB: actual))
                {
                    throw new InvalidOperationException(message: "R63 concurrent cache result mismatch.");
                }
            });

        if (calls != 1)
        {
            throw new InvalidOperationException(message: "R63 duplicated identical compilation.");
        }

        _ = cache.GetOrCompile(
            source: "source",
            profile: "vs",
            compile: static () => [9],
            reused: out var crossProfile);

        _ = cache.GetOrCompile(
            source: "source",
            profile: "cs",
            compile: static () => throw new InvalidOperationException(message: "Unexpected miss."),
            reused: out var hit);

        _ = cache.GetOrCompile(
            source: "other",
            profile: "cs",
            compile: static () => [8],
            reused: out var _);

        _ = cache.GetOrCompile(
            source: "source",
            profile: "vs",
            compile: static () => [9],
            reused: out var evicted);

        if (crossProfile || !hit || evicted)
        {
            throw new InvalidOperationException(message: "R63 cache key or eviction mismatch.");
        }

        var failure = cache.GetOrCompile(
            source: "fail",
            profile: "cs",
            compile: () => null,
            reused: out var _);

        var retry = cache.GetOrCompile(
            source: "fail",
            profile: "cs",
            compile: () => [7],
            reused: out var failedHit);

        if (failure is not null || retry is not [7] || failedHit)
        {
            throw new InvalidOperationException(message: "R63 cached an unsuccessful compilation.");
        }

        _ = cache.GetOrCompile(
            source: "large",
            profile: "cs",
            compile: static () => new byte[512],
            reused: out var _);

        _ = cache.GetOrCompile(
            source: "large",
            profile: "cs",
            compile: static () => [6],
            reused: out var oversizedHit);

        if (oversizedHit)
        {
            throw new InvalidOperationException(message: "R63 retained an oversized artifact.");
        }

        var bounded = new HostShaderBytecodeCache(
            maximumEntries: 4,
            maximumBytes: 256);

        _ = bounded.GetOrCompile(
            source: "keep",
            profile: "cs",
            compile: static () => [11],
            reused: out var _);

        _ = bounded.GetOrCompile(
            source: "oversized",
            profile: "cs",
            compile: static () => new byte[512],
            reused: out var _);

        var retained = bounded.GetOrCompile(
            source: "keep",
            profile: "cs",
            compile: () =>
                throw new InvalidOperationException(message: "R70 oversized artifact displaced a valid entry."),
            reused: out var retainedHit);

        if (!retainedHit || retained is not [11])
        {
            throw new InvalidOperationException(message: "R70 cache retention mismatch.");
        }

        Console.WriteLine(
            value:
            "[graphics-probe] IRX-R63: requests=16; compilations=1; profileIsolation=verified; LRU=verified; retry=verified; byteBudget=verified (CPU cache contract).");
    }
}
