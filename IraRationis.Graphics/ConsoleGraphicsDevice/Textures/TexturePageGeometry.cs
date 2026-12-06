// SPDX-License-Identifier: GPL-3.0-or-later
// Independently implemented immutable upload geometry; never caches guest contents.

using System.Runtime.CompilerServices;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Graphics.Resources;
using SnapshotRange = (ulong Address, ulong Bytes);

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private const int MaximumPageGeometryVariants = 8;
    private const int MaximumCachedPageRanges = 1024;
    private static readonly bool TexturePageGeometryCacheEnabled =
        Environment.GetEnvironmentVariable("IRX_DISABLE_TEXTURE_GEOMETRY_CACHE") != "1";
    private static readonly ConditionalWeakTable<HostTextureCopy, TexturePageGeometryBucket> TexturePageGeometry = new();
    private static long _textureGeometryHits;
    private static long _textureGeometryMisses;

    private readonly record struct TexturePageGeometryKey(TextureUploadSelection? Selection, int PageSize, int Leading);

    // Layout/columns belong to the existing immutable plan. The weak key avoids
    // retaining evicted plans. Each live plan holds at most 128 KiB of range payload.
    // No native handles, mapping epochs or guest addresses survive a cache lookup.
    private sealed class TexturePageGeometryBucket
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<TexturePageGeometryKey, SnapshotRange[]> _ranges = new();

        internal SnapshotRange[]? Find(TexturePageGeometryKey key)
        {
            lock (_gate)
            {
                return _ranges.GetValueOrDefault(key);
            }
        }

        internal void Remember(TexturePageGeometryKey key, ulong address, ReadOnlySpan<SnapshotRange> absolute)
        {
            if (absolute.IsEmpty || absolute.Length > MaximumCachedPageRanges)
            {
                return;
            }

            lock (_gate)
            {
                if (_ranges.Count >= MaximumPageGeometryVariants || _ranges.ContainsKey(key))
                {
                    return;
                }

                var relative = new SnapshotRange[absolute.Length];

                for (var index = 0; index < absolute.Length; index++)
                {
                    relative[index] = (absolute[index].Address - address, absolute[index].Bytes);
                }

                _ranges.Add(key, relative);
            }
        }
    }

    private static void VerifyTextureGeometryReuse(HostTextureCopy plan, TextureUploadSelection selection,
        ulong address, byte[] source, int pageSize)
    {
        var lru = new BoundedPlanCache<int, object>(2);
        var canonical = new object();
        lru.Publish(1, canonical);
        lru.Publish(2, new object());
        if (!lru.TryGet(1, out var existing) || !ReferenceEquals(existing, canonical) ||
            !ReferenceEquals(lru.Publish(1, new object()), canonical))
        {
            throw new InvalidOperationException("Plan cache canonical identity regression.");
        }
        lru.Publish(3, new object());
        if (lru.TryGet(2, out _) || !lru.TryGet(1, out _) || !lru.TryGet(3, out _))
        {
            throw new InvalidOperationException("Plan cache eviction regression.");
        }

        // Independently capture the cold path's ranges, then compare warm reads
        // at an unrelated address with the same alignment. Different contents
        // must be read, and failed reads must still fail after a cache hit.
        var expected = new List<SnapshotRange>();
        var first = new List<SnapshotRange>();
        var second = new List<SnapshotRange>();
        var rebased = address + 0x10000;
        var key = new TexturePageGeometryKey(selection, pageSize, (int)(address % (ulong)pageSize));
        var bucket = new TexturePageGeometryBucket();
        bucket.Remember(key, address, [(address, 4UL)]);

        if (bucket.Find(key) is not { Length: 1 } geometry || geometry[0] != (0UL, 4UL) ||
            bucket.Find(new TexturePageGeometryKey(selection, pageSize, key.Leading + 1)) is not null)
        {
            throw new InvalidOperationException("Texture geometry key or relative-address contract failed.");
        }

        // Derive the reference without the cache using the original marking
        // and collecting routines, rather than comparing two cache hits.
        var leading = key.Leading;
        var pageCount = (source.Length + leading + pageSize - 1) / pageSize;
        var pageMap = new byte[pageCount];
        var ranges = new SnapshotRange[(pageCount + 1) / 2];
        if (!MarkActiveTexturePages(plan, selection, pageMap, source.Length, pageSize, leading))
        {
            throw new InvalidOperationException("Texture geometry reference construction failed.");
        }

        var count = CollectActiveTextureRanges(0, source.Length, pageMap, pageSize, leading, ranges);
        for (var index = 0; index < count; index++)
        {
            expected.Add(ranges[index]);
        }

        bool ReadFirst(ulong from, Span<byte> target)
        {
            first.Add((from - address, (ulong)target.Length));
            target.Fill(0x31);
            return true;
        }

        bool ReadSecond(ulong from, Span<byte> target)
        {
            second.Add((from - rebased, (ulong)target.Length));
            target.Fill(0x72);
            return true;
        }

        if (!TryGatherTexturePages(plan, selection, address, source, pageSize, ReadFirst, out _) ||
            !TryGatherTexturePages(plan, selection, rebased, source, pageSize, ReadSecond, out _) ||
            !first.SequenceEqual(expected) || !second.SequenceEqual(expected) || count == 0 ||
            source[(int)expected[0].Address] != 0x72 ||
            TryGatherTexturePages(plan, selection, rebased, source, pageSize, static (_, _) => false, out _))
        {
            throw new InvalidOperationException("Texture geometry reuse changed live-read behavior.");
        }

        Console.WriteLine("[graphics-probe] Texture page geometry rebasing, fresh bytes and failed read contracts passed.");
    }
}
