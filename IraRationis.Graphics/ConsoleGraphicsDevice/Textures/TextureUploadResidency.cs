// /*
//  * @file TextureUploadResidency.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\TextureUploadResidency.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Buffers;
using System.Collections.Immutable;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using Run = (ulong SectionId, ulong ByteOffset, ulong ByteLength);
using SnapshotRange = (ulong Address, ulong Bytes);

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static bool MarkTexturePageRange(
        Span<byte> pages,
        ulong offset,
        ulong bytes,
        int sourceBytes,
        int pageSize,
        int leading)
    {
        if (bytes == 0 || offset > (ulong)sourceBytes || bytes > (ulong)sourceBytes - offset)
        {
            return false;
        }

        var start = (int)((offset + (ulong)leading) / (ulong)pageSize);
        var end = (int)((offset + bytes - 1 + (ulong)leading) / (ulong)pageSize);

        if (start == end)
        {
            pages[index: start] = 1;
        }
        else
        {
            pages
                .Slice(
                    start: start,
                    length: end - start + 1)
                .Fill(value: 1);
        }

        return true;
    }

    private static bool MarkActiveTexturePages(
        HostTextureCopy plan,
        TextureUploadSelection? selection,
        Span<byte> pages,
        int sourceBytes,
        int pageSize,
        int leading)
    {
        var plane = plan.Layout.Planes[0];
        var patterns = plane.Patterns();

        for (var subresource = 0; subresource < plan.Pitches.Length; subresource++)
        {
            if (selection is { } selected
                && !selected.Contains(
                    index: subresource,
                    levels: plane.Mips.Length))
            {
                continue;
            }

            var mipIndex = subresource % plane.Mips.Length;
            var mip = plane.Mips[mipIndex];
            var origin = plane.Offset + (ulong)(subresource / plane.Mips.Length) * plane.SliceSize + mip.Offset;

            if (plane.Mode == 0)
            {
                var rowBytes = (ulong)mip.Width * plane.Bytes;
                var pitch = (ulong)mip.Pitch * plane.Bytes;

                if (rowBytes == pitch)
                {
                    if (!MarkTexturePageRange(
                            pages: pages,
                            offset: origin,
                            bytes: rowBytes * mip.Height,
                            sourceBytes: sourceBytes,
                            pageSize: pageSize,
                            leading: leading))
                    {
                        return false;
                    }

                    continue;
                }

                for (var y = 0U; y < mip.Height; y++)
                {
                    if (!MarkTexturePageRange(
                            pages: pages,
                            offset: origin + y * pitch,
                            bytes: rowBytes,
                            sourceBytes: sourceBytes,
                            pageSize: pageSize,
                            leading: leading))
                    {
                        return false;
                    }
                }

                continue;
            }

            // Match the existing detiler's address equation exactly, including mip tails.
            // Work is O(active blocks); OS reads are coalesced at page granularity.
            var columns = plan.Columns[mipIndex];

            for (var y = 0U; y < mip.Height; y++)
            {
                var tiledY = y + mip.TailY;

                var rowBase = origin
                    + (ulong)(tiledY / plane.TileHeight) * (mip.Pitch / plane.TileWidth) * plane.Alignment;

                var rowPattern = patterns[1][tiledY % plane.TileHeight] | patterns[2][0];

                foreach (var column in columns)
                {
                    if (!MarkTexturePageRange(
                            pages: pages,
                            offset: rowBase + (column | rowPattern),
                            bytes: plane.Bytes,
                            sourceBytes: sourceBytes,
                            pageSize: pageSize,
                            leading: leading))
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    private static bool TryGatherTexturePages(
        HostTextureCopy plan,
        TextureUploadSelection? selection,
        ulong address,
        byte[] source,
        int pageSize,
        TexturePageReader reader,
        out string failure,
        bool verifyAuthority = false,
        ImmutableArray<Run> expectedBacking = default)
    {
        failure = "invalid snapshot extent or view";

        if (address == 0
            || plan.Layout.Size == 0
            || plan.Layout.Size > (ulong)source.Length
            || plan.Layout.Size > ulong.MaxValue - address
            || pageSize is <= 0 or > 65536
            || (selection is { } range && !range.Valid(plan: plan)))
        {
            return false;
        }

        var sourceBytes = (int)plan.Layout.Size;
        var leading = (int)(address % (ulong)pageSize);

        var key = new TexturePageGeometryKey(
            Selection: selection,
            PageSize: pageSize,
            Leading: leading);

        var geometry = TexturePageGeometryCacheEnabled
            ? TexturePageGeometry.GetValue(
                key: plan,
                createValueCallback: static _ => new TexturePageGeometryBucket())
            : null;

        var cached = geometry?.Find(key: key);
        SnapshotRange[]? rentedRanges = null;

        try
        {
            int rangeCount;

            if (cached is not null)
            {
                rangeCount = cached.Length;
                rentedRanges = ArrayPool<SnapshotRange>.Shared.Rent(minimumLength: rangeCount);

                for (var index = 0; index < rangeCount; index++)
                {
                    var relative = cached[index];
                    rentedRanges[index] = (address + relative.Address, relative.Bytes);
                }

                Interlocked.Increment(location: ref _textureGeometryHits);
            }
            else
            {
                Interlocked.Increment(location: ref _textureGeometryMisses);
                var count = checked((int)(((long)sourceBytes + leading + pageSize - 1) / pageSize));
                var rented = ArrayPool<byte>.Shared.Rent(minimumLength: count);

                try
                {
                    var pages = rented.AsSpan(
                        start: 0,
                        length: count);

                    pages.Clear();
                    failure = "active source footprint out of bounds";

                    if (!MarkActiveTexturePages(
                            plan: plan,
                            selection: selection,
                            pages: pages,
                            sourceBytes: sourceBytes,
                            pageSize: pageSize,
                            leading: leading))
                    {
                        return false;
                    }

                    rentedRanges = ArrayPool<SnapshotRange>.Shared.Rent(minimumLength: (count + 1) / 2);

                    rangeCount = CollectActiveTextureRanges(
                        address: address,
                        sourceBytes: sourceBytes,
                        pages: pages,
                        pageSize: pageSize,
                        leading: leading,
                        ranges: rentedRanges);

                    if (rangeCount == 0)
                    {
                        failure = "no active pages";

                        return false;
                    }

                    geometry?.Remember(
                        key: key,
                        address: address,
                        absolute: rentedRanges.AsSpan(
                            start: 0,
                            length: rangeCount));
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(array: rented);
                }
            }

            // Only immutable relative geometry is reused. Read live bytes and
            // establish mapping/producer authority on every invocation.
            var ranges = rentedRanges;

            if (!verifyAuthority)
            {
                return TryReadActiveTextureRanges(
                    address: address,
                    source: source.AsSpan(
                        start: 0,
                        length: sourceBytes),
                    ranges: ranges.AsSpan(
                        start: 0,
                        length: rangeCount),
                    reader: reader,
                    failure: out failure);
            }

            var readFailure = string.Empty;

            bool ReadPages()
            {
                return TryReadActiveTextureRanges(
                    address: address,
                    source: source.AsSpan(
                        start: 0,
                        length: sourceBytes),
                    ranges: ranges.AsSpan(
                        start: 0,
                        length: rangeCount),
                    reader: reader,
                    failure: out readFailure);
            }

            var status = CaptureCpuTextureBytes(
                address: address,
                bytes: plan.Layout.Size,
                expected: expectedBacking,
                read: ReadPages,
                failure: out failure,
                activeRanges: ranges.AsSpan(
                    start: 0,
                    length: rangeCount));

            if (readFailure.Length != 0)
            {
                failure = $"{failure}; {readFailure}";
            }

            return status == MappedTextureSnapshotStatus.Captured;
        }
        finally
        {
            if (rentedRanges is not null)
            {
                ArrayPool<SnapshotRange>.Shared.Return(array: rentedRanges);
            }
        }
    }

    private static int CollectActiveTextureRanges(
        ulong address,
        int sourceBytes,
        ReadOnlySpan<byte> pages,
        int pageSize,
        int leading,
        Span<SnapshotRange> ranges)
    {
        var count = 0;

        for (var page = 0; page < pages.Length;)
        {
            if (pages[index: page] == 0)
            {
                page++;

                continue;
            }

            var firstPage = page++;

            while (page < pages.Length && pages[index: page] != 0)
            {
                page++;
            }

            var start = Math.Max(
                val1: 0L,
                val2: (long)firstPage * pageSize - leading);

            var end = Math.Min(
                val1: sourceBytes,
                val2: (long)page * pageSize - leading);

            ranges[index: count++] = (address + (ulong)start, (ulong)(end - start));
        }

        return count;
    }

    private static bool TryReadActiveTextureRanges(
        ulong address,
        Span<byte> source,
        ReadOnlySpan<SnapshotRange> ranges,
        TexturePageReader reader,
        out string failure)
    {
        foreach (var range in ranges)
        {
            var offset = (int)(range.Address - address);

            if (!reader(
                    address: range.Address,
                    target: source.Slice(
                        start: offset,
                        length: (int)range.Bytes)))
            {
                failure = $"unreadable active pages at 0x{range.Address:X}, offset 0x{offset:X}, bytes {range.Bytes}";

                return false;
            }
        }

        failure = string.Empty;

        return true;
    }

    private static CpuTextureAuthority AssessCpuTextureRange(
        GpuWriteRangeHistory history,
        bool incomplete,
        ulong address,
        ulong bytes,
        out (ulong Start, ulong End) overlap)
    {
        overlap = default((ulong Start, ulong End));

        if (address == 0 || bytes == 0 || bytes > ulong.MaxValue - address)
        {
            return CpuTextureAuthority.InvalidExtent;
        }

        if (incomplete)
        {
            return CpuTextureAuthority.HistoryIncomplete;
        }

        return history.TryGetOverlap(
            start: address,
            bytes: bytes,
            range: out overlap)
            ? CpuTextureAuthority.HistoricalOverlap
            : CpuTextureAuthority.Available;
    }

    // Synchronous consumers may use this contract after their preceding command boundary.
    // CPU uploads remain snapshots, not permanent GPU-writer publications.
    private static bool TryPrepareOrderedSampledTextureSource(
        nint queue,
        PlanarColorTextureBinding binding,
        out string reason,
        ImmutableArray<Run> expectedBacking = default)
    {
        reason = string.Empty;

        if (queue == 0 || !IsTextureSourceCurrent(source: binding.Source))
        {
            reason = "stale descriptor or invalid queue";

            return false;
        }

        var readiness = GetSampledTextureReadiness(
            binding: binding,
            queue: queue);

        if (readiness == SampledTextureReadiness.Ready)
        {
            return true;
        }

        if (readiness != SampledTextureReadiness.Missing || binding.DepthPlaneSubresource.HasValue)
        {
            reason = $"GPU readiness={readiness}; CPU fallback not applicable";

            return false;
        }

        if (!UploadSampledTextureView(
                queue: queue,
                binding: binding,
                failure: out var failure,
                expectedBacking: expectedBacking,
                requireBackingIdentity: true))
        {
            reason = $"GPU readiness={readiness}; {failure}";

            return false;
        }

        return true;
    }

    private static bool UploadSampledTextureView(
        nint queue,
        PlanarColorTextureBinding binding,
        out string failure,
        OrderedTextureUploads? ordered = null,
        ImmutableArray<Run> expectedBacking = default,
        bool requireBackingIdentity = false)
    {
        failure = "stale or unsupported sampled view";
        var source = binding.Source;

        if (binding.DepthPlaneSubresource.HasValue
            || !IsTextureSourceCurrent(source: source)
            || GetSampledTextureReadiness(
                binding: binding,
                queue: queue)
            != SampledTextureReadiness.Missing)
        {
            return false;
        }

        var resource = (ResourceObject*)source.Resource;
        var description = resource->Description;

        if (description.Dimension != 3 || (description.Flags & TextureGpuWriteFlags) != 0)
        {
            return false;
        }

        uint firstMip = 0, firstSlice = 0;
        uint mips = description.MipLevels, slices = description.DepthOrArraySize;

        if (source.Description is { } view)
        {
            if (view.Length != 40
                || ReadDescriptorUInt32(
                    bytes: view,
                    offset: 4) is not (4 or 5))
            {
                return false;
            }

            firstMip = ReadDescriptorUInt32(
                bytes: view,
                offset: 16);

            if (firstMip >= mips)
            {
                return false;
            }

            var count = ReadDescriptorUInt32(
                bytes: view,
                offset: 20);

            mips = count == uint.MaxValue
                ? mips - firstMip
                : count;

            if (ReadDescriptorUInt32(
                    bytes: view,
                    offset: 4)
                == 5)
            {
                firstSlice = ReadDescriptorUInt32(
                    bytes: view,
                    offset: 24);

                slices = ReadDescriptorUInt32(
                    bytes: view,
                    offset: 28);
            }
            else
            {
                slices = 1;
            }
        }

        var selection = new TextureUploadSelection(
            FirstMip: firstMip,
            Mips: mips,
            FirstSlice: firstSlice,
            Slices: slices);

        if (!UploadTextureTexture(
                queue: queue,
                guest: source.Resource,
                host: binding.Host,
                failure: out failure,
                ordered: ordered,
                selection: selection,
                expectedBacking: expectedBacking,
                requireBackingIdentity: requireBackingIdentity))
        {
            return false;
        }

        if (!IsTextureSourceCurrent(source: source))
        {
            failure = "sampled descriptor changed during upload";

            return false;
        }

        return true;
    }

    private static bool HasUploadedSampledView(
        PlanarColorTextureBinding[] textures,
        int index,
        uint uploadedMask)
    {
        var current = textures[index];

        for (var previousIndex = 0; previousIndex < index; previousIndex++)
        {
            if ((uploadedMask & (1U << previousIndex)) == 0)
            {
                continue;
            }

            var previous = textures[previousIndex];

            if (previous.Host != current.Host
                || previous.Source.Resource != current.Source.Resource
                || previous.Source.Generation != current.Source.Generation)
            {
                continue;
            }

            var sameView = current.Source.Description is { } view
                ? previous.Source.Description is { } prior
                && view
                    .AsSpan()
                    .SequenceEqual(other: prior)
                : previous.Source.Description is null;

            if (sameView)
            {
                return true;
            }
        }

        return false;
    }

    private static void VerifyCpuTextureAuthorityRanges()
    {
        var history = new GpuWriteRangeHistory(capacity: 2);

        if (!history.TryAdd(
                start: 0x1000,
                bytes: 0x100)
            || AssessCpuTextureRange(
                history: history,
                incomplete: false,
                address: 0x1100,
                bytes: 0x100,
                overlap: out var _)
            != CpuTextureAuthority.Available
            || AssessCpuTextureRange(
                history: history,
                incomplete: false,
                address: 0x1080,
                bytes: 0x100,
                overlap: out var overlap)
            != CpuTextureAuthority.HistoricalOverlap
            || overlap != (0x1000UL, 0x1100UL)
            || AssessCpuTextureRange(
                history: history,
                incomplete: true,
                address: 0x2000,
                bytes: 0x100,
                overlap: out var _)
            != CpuTextureAuthority.HistoryIncomplete
            || AssessCpuTextureRange(
                history: history,
                incomplete: false,
                address: 0,
                bytes: 0x100,
                overlap: out var _)
            != CpuTextureAuthority.InvalidExtent
            || AssessCpuTextureRange(
                history: history,
                incomplete: false,
                address: ulong.MaxValue,
                bytes: 2,
                overlap: out var _)
            != CpuTextureAuthority.InvalidExtent)
        {
            throw new InvalidOperationException(message: "CPU texture authority range contract failed.");
        }

        Console.WriteLine(value: "[graphics-probe] CPU texture authority range and refusal contracts passed.");
    }

    private static void VerifyViewScopedTextureUpload()
    {
        VerifyCpuTextureAuthorityRanges();

        var description = new ResourceDescription
        {
            Dimension = 3, Width = 128, Height = 128, DepthOrArraySize = 2,
            MipLevels = 3, SampleCount = 1, Format = 28, Layout = 1
        };

        if (!TryPlanTextureTexture(
                description: description,
                plan: out var plan)
            || plan == null)
        {
            throw new InvalidOperationException(message: "View-scoped upload test layout refused.");
        }

        var selection = new TextureUploadSelection(
            FirstMip: 1,
            Mips: 1,
            FirstSlice: 1,
            Slices: 1);

        const ulong address = 0x100003;
        const int pageSize = 4096;
        var plane = plan.Layout.Planes[0];
        var mip = plane.Mips[1];
        var start = plane.Offset + plane.SliceSize + mip.Offset;
        var end = start + (ulong)(mip.Height - 1) * mip.Pitch * plane.Bytes + (ulong)mip.Width * plane.Bytes;
        var expectedFirstPage = (address + start) / pageSize;
        var expectedLastPage = (address + end - 1) / pageSize;
        var source = new byte[(int)plan.Layout.Size];
        var destination = new byte[(int)plan.Bytes];

        Array.Fill(
            array: destination,
            value: (byte)0x5a);

        var calls = 0;

        bool ReadSelected(
            ulong from,
            Span<byte> target)
        {
            calls++;

            if (from / pageSize < expectedFirstPage || (from + (ulong)target.Length - 1) / pageSize > expectedLastPage)
            {
                return false;
            }

            target.Fill(value: 0x9d);

            return true;
        }

        if (!TryGatherTexturePages(
                plan: plan,
                selection: selection,
                address: address,
                source: source,
                pageSize: pageSize,
                reader: ReadSelected,
                failure: out var _)
            || calls == 0
            || !DetileTextureTexture(
                plan: plan,
                source: source,
                destination: destination,
                selection: selection)
            || destination[(int)plan.Offsets[4]] != 0x9d
            || destination[0] != 0x5a
            || destination[(int)plan.Offsets[3]] != 0x5a
            || destination[(int)plan.Offsets[5]] != 0x5a)
        {
            throw new InvalidOperationException(message: "View-scoped upload read or subresource isolation failed.");
        }

        if (TryGatherTexturePages(
                plan: plan,
                selection: selection,
                address: address,
                source: source,
                pageSize: pageSize,
                reader: static (_, _) => false,
                failure: out var _)
            || TryGatherTexturePages(
                plan: plan,
                selection: new TextureUploadSelection(
                    FirstMip: 3,
                    Mips: 1,
                    FirstSlice: 0,
                    Slices: 1),
                address: address,
                source: source,
                pageSize: pageSize,
                reader: ReadSelected,
                failure: out var _))
        {
            throw new InvalidOperationException(
                message: "View-scoped upload accepted missing active pages or invalid view.");
        }

        VerifyTextureGeometryReuse(
            plan: plan,
            selection: selection,
            address: address,
            source: source,
            pageSize: pageSize);

        Console.WriteLine(
            value:
            "[graphics-probe] View-scoped texture snapshot, selected slice/mip isolation and missing-page refusal passed (CPU only).");
    }

    private readonly record struct TextureUploadSelection(
        uint FirstMip,
        uint Mips,
        uint FirstSlice,
        uint Slices)
    {
        internal bool Valid(
            HostTextureCopy plan)
        {
            var plane = plan.Layout.Planes[0];

            return Mips != 0
                && Slices != 0
                && FirstMip < plane.Mips.Length
                && Mips <= (uint)plane.Mips.Length - FirstMip
                && FirstSlice < plane.Slices
                && Slices <= plane.Slices - FirstSlice;
        }

        internal bool Contains(
            int index,
            int levels)
        {
            var mip = (uint)(index % levels);
            var slice = (uint)(index / levels);

            return mip >= FirstMip && mip - FirstMip < Mips && slice >= FirstSlice && slice - FirstSlice < Slices;
        }

        internal bool IsWhole(
            HostTextureCopy plan)
        {
            var plane = plan.Layout.Planes[0];

            return FirstMip == 0 && FirstSlice == 0 && Mips == plane.Mips.Length && Slices == plane.Slices;
        }
    }

    private delegate bool TexturePageReader(
        ulong address,
        Span<byte> target);
}
