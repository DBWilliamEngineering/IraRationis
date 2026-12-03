// SPDX-License-Identifier: GPL-3.0-or-later
/*
 * @file TextureUploadResidency.cs
 * @description Bounded view-scoped guest texture snapshots.
 * @author Damon William
 * @date 2026-12-03
 * @details Only pages containing active texels or compressed blocks are required.
 * Missing active data is a hard failure; no zero filling or stale GPU substitution.
 */

using System.Buffers;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static bool MarkTexturePageRange(Span<byte> pages, ulong offset, ulong bytes, int sourceBytes,
        int pageSize, int leading)
    {
        if (bytes == 0 || offset > (ulong)sourceBytes || bytes > (ulong)sourceBytes - offset)
        {
            return false;
        }

        var start = (int)((offset + (ulong)leading) / (ulong)pageSize);
        var end = (int)((offset + bytes - 1 + (ulong)leading) / (ulong)pageSize);

        if (start == end)
        {
            pages[start] = 1;
        }
        else
        {
            pages.Slice(start, end - start + 1).Fill(1);
        }

        return true;
    }

    private static bool MarkActiveTexturePages(HostTextureCopy plan, TextureUploadSelection? selection,
        Span<byte> pages, int sourceBytes, int pageSize, int leading)
    {
        var plane = plan.Layout.Planes[0];
        var patterns = plane.Patterns();

        for (var subresource = 0; subresource < plan.Pitches.Length; subresource++)
        {
            if (selection is { } selected && !selected.Contains(subresource, plane.Mips.Length))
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
                    if (!MarkTexturePageRange(pages, origin, rowBytes * mip.Height, sourceBytes, pageSize, leading))
                    {
                        return false;
                    }

                    continue;
                }

                for (var y = 0U; y < mip.Height; y++)
                {
                    if (!MarkTexturePageRange(pages, origin + y * pitch, rowBytes, sourceBytes, pageSize, leading))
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
                var rowBase = origin + (ulong)(tiledY / plane.TileHeight) *
                    (mip.Pitch / plane.TileWidth) * plane.Alignment;
                var rowPattern = patterns[1][tiledY % plane.TileHeight] | patterns[2][0];

                foreach (var column in columns)
                {
                    if (!MarkTexturePageRange(pages, rowBase + (column | rowPattern), plane.Bytes,
                            sourceBytes, pageSize, leading))
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    private static bool TryGatherTexturePages(HostTextureCopy plan, TextureUploadSelection? selection,
        ulong address, Span<byte> source, int pageSize, TexturePageReader reader, out string failure)
    {
        failure = "invalid snapshot extent or view";

        if (address == 0 || source.IsEmpty || (ulong)source.Length != plan.Layout.Size ||
            (ulong)source.Length > ulong.MaxValue - address || pageSize is <= 0 or > 65536 ||
            (selection is { } range && !range.Valid(plan)))
        {
            return false;
        }

        var leading = (int)(address % (ulong)pageSize);
        var count = checked((source.Length + leading + pageSize - 1) / pageSize);
        var rented = ArrayPool<byte>.Shared.Rent(count);

        try
        {
            var pages = rented.AsSpan(0, count);
            pages.Clear();
            failure = "active source footprint out of bounds";

            if (!MarkActiveTexturePages(plan, selection, pages, source.Length, pageSize, leading))
            {
                return false;
            }

            var readAny = false;

            for (var page = 0; page < count;)
            {
                if (pages[page] == 0)
                {
                    page++;

                    continue;
                }

                var first = page++;

                while (page < count && pages[page] != 0)
                {
                    page++;
                }

                var start = Math.Max(0, first * pageSize - leading);
                var end = Math.Min(source.Length, page * pageSize - leading);

                if (end <= start || !reader(address + (ulong)start, source.Slice(start, end - start)))
                {
                    failure =
                        $"unreadable active pages: address=0x{address + (ulong)start:X}; offset=0x{start:X}; bytes={end - start}";

                    return false;
                }

                readAny = true;
            }

            failure = readAny ? string.Empty : "no active pages";

            return readAny;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static bool VerifyCpuTextureFallbackAuthority(ResourceObject* resource)
    {
        if ((resource->Description.Flags & 7U) != 0 ||
            !ResourceFootprint(resource->Description, out var extent))
        {
            return false;
        }

        lock (GpuWritableBackingGate)
        {
            return !_gpuWritableBackingHistoryIncomplete
                   && !HasGpuWritableBackingOverlap(resource->Address, extent.Size);
        }
    }

    private static bool UploadSampledTextureView(nint queue, PlanarColorTextureBinding binding,
        OrderedTextureUploads? ordered = null)
    {
        var source = binding.Source;

        if (binding.DepthPlaneSubresource.HasValue || !IsTextureSourceCurrent(source) ||
            GetSampledTextureReadiness(binding, queue) != SampledTextureReadiness.Missing)
        {
            return false;
        }

        var resource = (ResourceObject*)source.Resource;
        var description = resource->Description;

        if (description.Dimension != 3 || (description.Flags & 7U) != 0)
        {
            return false;
        }

        uint firstMip = 0, firstSlice = 0;
        uint mips = description.MipLevels, slices = description.DepthOrArraySize;

        if (source.Description is { } view)
        {
            if (view.Length != 40 || ReadDescriptorUInt32(view, 4) is not (4 or 5))
            {
                return false;
            }

            firstMip = ReadDescriptorUInt32(view, 16);

            if (firstMip >= mips)
            {
                return false;
            }

            var count = ReadDescriptorUInt32(view, 20);
            mips = count == uint.MaxValue ? mips - firstMip : count;

            if (ReadDescriptorUInt32(view, 4) == 5)
            {
                firstSlice = ReadDescriptorUInt32(view, 24);
                slices = ReadDescriptorUInt32(view, 28);
            }
            else
            {
                slices = 1;
            }
        }

        var selection = new TextureUploadSelection(firstMip, mips, firstSlice, slices);

        return UploadTextureTexture(queue, source.Resource, binding.Host, ordered, selection: selection) &&
               IsTextureSourceCurrent(source);
    }

    private static bool HasUploadedSampledView(PlanarColorTextureBinding[] textures, int index, uint uploadedMask)
    {
        var current = textures[index];

        for (var previousIndex = 0; previousIndex < index; previousIndex++)
        {
            if ((uploadedMask & (1U << previousIndex)) == 0)
            {
                continue;
            }

            var previous = textures[previousIndex];

            if (previous.Host != current.Host || previous.Source.Resource != current.Source.Resource ||
                previous.Source.Generation != current.Source.Generation)
            {
                continue;
            }

            var sameView = current.Source.Description is { } view
                ? previous.Source.Description is { } prior && view.AsSpan().SequenceEqual(prior)
                : previous.Source.Description is null;

            if (sameView)
            {
                return true;
            }
        }

        return false;
    }

    private static void VerifyViewScopedTextureUpload()
    {
        var description = new ResourceDescription
        {
            Dimension = 3, Width = 128, Height = 128, DepthOrArraySize = 2,
            MipLevels = 3, SampleCount = 1, Format = 28, Layout = 1
        };

        if (!TryPlanTextureTexture(description, out var plan) || plan == null)
        {
            throw new InvalidOperationException("View-scoped upload test layout refused.");
        }

        var selection = new TextureUploadSelection(1, 1, 1, 1);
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
        Array.Fill(destination, (byte)0x5a);
        var calls = 0;

        bool ReadSelected(ulong from, Span<byte> target)
        {
            calls++;

            if (from / pageSize < expectedFirstPage || (from + (ulong)target.Length - 1) / pageSize > expectedLastPage)
            {
                return false;
            }

            target.Fill(0x9d);

            return true;
        }

        if (!TryGatherTexturePages(plan, selection, address, source, pageSize, ReadSelected, out _) || calls == 0 ||
            !DetileTextureTexture(plan, source, destination, selection) ||
            destination[(int)plan.Offsets[4]] != 0x9d || destination[0] != 0x5a ||
            destination[(int)plan.Offsets[3]] != 0x5a || destination[(int)plan.Offsets[5]] != 0x5a)
        {
            throw new InvalidOperationException("View-scoped upload read or subresource isolation failed.");
        }

        if (TryGatherTexturePages(plan, selection, address, source, pageSize,
                static (_, _) => false, out _) ||
            TryGatherTexturePages(plan, new TextureUploadSelection(3, 1, 0, 1), address, source, pageSize,
                ReadSelected, out _))
        {
            throw new InvalidOperationException("View-scoped upload accepted missing active pages or invalid view.");
        }

        Console.WriteLine(
            "[graphics-probe] View-scoped texture snapshot, selected slice/mip isolation and missing-page refusal passed (CPU only).");
    }

    private readonly record struct TextureUploadSelection(uint FirstMip, uint Mips, uint FirstSlice, uint Slices)
    {
        internal bool Valid(HostTextureCopy plan)
        {
            var plane = plan.Layout.Planes[0];

            return Mips != 0 && Slices != 0 && FirstMip < plane.Mips.Length &&
                   Mips <= (uint)plane.Mips.Length - FirstMip && FirstSlice < plane.Slices &&
                   Slices <= plane.Slices - FirstSlice;
        }

        internal bool Contains(int index, int levels)
        {
            var mip = (uint)(index % levels);
            var slice = (uint)(index / levels);

            return mip >= FirstMip && mip - FirstMip < Mips &&
                   slice >= FirstSlice && slice - FirstSlice < Slices;
        }

        internal bool IsWhole(HostTextureCopy plan)
        {
            var plane = plan.Layout.Planes[0];

            return FirstMip == 0 && FirstSlice == 0 && Mips == plane.Mips.Length && Slices == plane.Slices;
        }
    }

    private delegate bool TexturePageReader(ulong address, Span<byte> target);
}
