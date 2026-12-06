// /*
//  * @file TexturePageGeometry.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\TexturePageGeometry.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.CompilerServices;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Textures.Models;
using SnapshotRange = (ulong Address, ulong Bytes);

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private const int MaximumPageGeometryVariants = 8;

    private const int MaximumCachedPageRanges = 1024;

    private static readonly bool TexturePageGeometryCacheEnabled =
        Environment.GetEnvironmentVariable(variable: "IRX_DISABLE_TEXTURE_GEOMETRY_CACHE") != "1";

    private static readonly ConditionalWeakTable<HostTextureCopy, TexturePageGeometryBucket>
        TexturePageGeometry = new();

    private static long _textureGeometryHits;

    private static long _textureGeometryMisses;

    private static void VerifyTextureGeometryReuse(
        HostTextureCopy plan,
        TextureUploadSelection selection,
        ulong address,
        byte[] source,
        int pageSize)
    {
        var lru = new BoundedPlanCache<int, object>(capacity: 2);
        var canonical = new object();

        lru.Publish(
            key: 1,
            candidate: canonical);

        lru.Publish(
            key: 2,
            candidate: new object());

        if (!lru.TryGet(
                key: 1,
                plan: out var existing)
            || !ReferenceEquals(
                objA: existing,
                objB: canonical)
            || !ReferenceEquals(
                objA: lru.Publish(
                    key: 1,
                    candidate: new object()),
                objB: canonical))
        {
            throw new InvalidOperationException(message: "Plan cache canonical identity regression.");
        }

        lru.Publish(
            key: 3,
            candidate: new object());

        if (lru.TryGet(
                key: 2,
                plan: out var _)
            || !lru.TryGet(
                key: 1,
                plan: out var _)
            || !lru.TryGet(
                key: 3,
                plan: out var _))
        {
            throw new InvalidOperationException(message: "Plan cache eviction regression.");
        }

        // Independently capture the cold path's ranges, then compare warm reads
        // at an unrelated address with the same alignment. Different contents
        // must be read, and failed reads must still fail after a cache hit.
        var expected = new List<SnapshotRange>();
        var first = new List<SnapshotRange>();
        var second = new List<SnapshotRange>();
        var rebased = address + 0x10000;

        var key = new TexturePageGeometryKey(
            Selection: selection,
            PageSize: pageSize,
            Leading: (int)(address % (ulong)pageSize));

        var bucket = new TexturePageGeometryBucket();

        bucket.Remember(
            key: key,
            address: address,
            absolute: [(address, 4UL)]);

        if (bucket.Find(key: key) is not { Length: 1 } geometry
            || geometry[0] != (0UL, 4UL)
            || bucket.Find(
                key: new TexturePageGeometryKey(
                    Selection: selection,
                    PageSize: pageSize,
                    Leading: key.Leading + 1)) is not null)
        {
            throw new InvalidOperationException(message: "Texture geometry key or relative-address contract failed.");
        }

        // Derive the reference without the cache using the original marking
        // and collecting routines, rather than comparing two cache hits.
        var leading = key.Leading;
        var pageCount = (source.Length + leading + pageSize - 1) / pageSize;
        var pageMap = new byte[pageCount];
        var ranges = new SnapshotRange[(pageCount + 1) / 2];

        if (!MarkActiveTexturePages(
                plan: plan,
                selection: selection,
                pages: pageMap,
                sourceBytes: source.Length,
                pageSize: pageSize,
                leading: leading))
        {
            throw new InvalidOperationException(message: "Texture geometry reference construction failed.");
        }

        var count = CollectActiveTextureRanges(
            address: 0,
            sourceBytes: source.Length,
            pages: pageMap,
            pageSize: pageSize,
            leading: leading,
            ranges: ranges);

        for (var index = 0; index < count; index++)
        {
            expected.Add(item: ranges[index]);
        }

        bool ReadFirst(
            ulong from,
            Span<byte> target)
        {
            first.Add(item: (from - address, (ulong)target.Length));
            target.Fill(value: 0x31);

            return true;
        }

        bool ReadSecond(
            ulong from,
            Span<byte> target)
        {
            second.Add(item: (from - rebased, (ulong)target.Length));
            target.Fill(value: 0x72);

            return true;
        }

        if (!TryGatherTexturePages(
                plan: plan,
                selection: selection,
                address: address,
                source: source,
                pageSize: pageSize,
                reader: ReadFirst,
                failure: out var _)
            || !TryGatherTexturePages(
                plan: plan,
                selection: selection,
                address: rebased,
                source: source,
                pageSize: pageSize,
                reader: ReadSecond,
                failure: out var _)
            || !first.SequenceEqual(second: expected)
            || !second.SequenceEqual(second: expected)
            || count == 0
            || source[(int)expected[index: 0].Address] != 0x72
            || TryGatherTexturePages(
                plan: plan,
                selection: selection,
                address: rebased,
                source: source,
                pageSize: pageSize,
                reader: static (_, _) => false,
                failure: out var _))
        {
            throw new InvalidOperationException(message: "Texture geometry reuse changed live-read behavior.");
        }

        Console.WriteLine(
            value: "[graphics-probe] Texture page geometry rebasing, fresh bytes and failed read contracts passed.");
    }

    private readonly record struct TexturePageGeometryKey(
        TextureUploadSelection? Selection,
        int PageSize,
        int Leading);

    // Layout/columns belong to the existing immutable plan. The weak key avoids
    // retaining evicted plans. Each live plan holds at most 128 KiB of range payload.
    // No native handles, mapping epochs or guest addresses survive a cache lookup.
    private sealed class TexturePageGeometryBucket
    {
        private readonly Lock _gate = new();

        private readonly Dictionary<TexturePageGeometryKey, SnapshotRange[]> _ranges = new();

        internal SnapshotRange[]? Find(
            TexturePageGeometryKey key)
        {
            lock (_gate)
            {
                return _ranges.GetValueOrDefault(key: key);
            }
        }

        internal void Remember(
            TexturePageGeometryKey key,
            ulong address,
            ReadOnlySpan<SnapshotRange> absolute)
        {
            if (absolute.IsEmpty || absolute.Length > MaximumCachedPageRanges)
            {
                return;
            }

            lock (_gate)
            {
                if (_ranges.Count >= MaximumPageGeometryVariants || _ranges.ContainsKey(key: key))
                {
                    return;
                }

                var relative = new SnapshotRange[absolute.Length];

                for (var index = 0; index < absolute.Length; index++)
                {
                    relative[index] = (absolute[index: index].Address - address, absolute[index: index].Bytes);
                }

                _ranges.Add(
                    key: key,
                    value: relative);
            }
        }
    }
}
