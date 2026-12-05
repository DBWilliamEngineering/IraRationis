/*
 * @file NativeBufferArena.cs
 * @description Packs caller-proven backing ranges into shared workgroup staging.
 * @author Damon William
 * @date 2026-12-05
 */

namespace IraRationis.Shaders.Compute.Workgroups;

/// <summary>
/// Canonical packed staging for a synthetic descriptor table. Overlapping and adjacent
/// intervals of the same backing identity share storage. View permissions remain separate.
/// Does not itself establish physical authority or acquire a mapping lease.
/// </summary>
public sealed class NativeBufferArena
{
    internal const int MaximumViews = 4096;
    private const int MaximumBytes = 256 * 1024 * 1024;
    private readonly IntegerWorkgroupBuffer[] _bindings;
    private readonly NativeBufferSegment[] _segments;
    private readonly NativeBufferDescriptor[] _descriptors;

    private NativeBufferArena(IntegerWorkgroupBuffer[] bindings, NativeBufferSegment[] segments,
        NativeBufferDescriptor[] descriptors, int words)
    {
        _bindings = bindings;
        _segments = segments;
        _descriptors = descriptors;
        WordCount = words;
    }

    public int WordCount { get; }
    public int WriteMaskCount
    {
        get
        {
            return (WordCount + 63) / 64;
        }
    }

    public int ViewCount
    {
        get
        {
            return _bindings.Length;
        }
    }

    public ReadOnlySpan<NativeBufferSegment> Segments
    {
        get
        {
            return _segments;
        }
    }

    internal ReadOnlySpan<IntegerWorkgroupBuffer> Bindings
    {
        get
        {
            return _bindings;
        }
    }

    internal ReadOnlySpan<NativeBufferDescriptor> Descriptors
    {
        get
        {
            return _descriptors;
        }
    }

    public static NativeBufferArena Create(ReadOnlySpan<NativeBufferRegion> views, int maximumBytes = MaximumBytes)
    {
        return Create(views, [], maximumBytes);
    }

    public static NativeBufferArena Create(ReadOnlySpan<NativeBufferRegion> views,
        ReadOnlySpan<NativeBufferDescriptor> descriptors, int maximumBytes = MaximumBytes)
    {
        if (views.Length is < 1 or > MaximumViews || descriptors.Length > MaximumViews ||
            maximumBytes is < sizeof(uint) or > MaximumBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(views), "Arena dimensions exceed the reference budget.");
        }

        var ordered = new (NativeBufferRegion View, int Index)[views.Length];
        var bindings = new IntegerWorkgroupBuffer[views.Length];
        var table = PrepareDescriptors(descriptors, views.Length);

        for (var index = 0; index < views.Length; index++)
        {
            var view = views[index];
            if (view.BackingIdentity == 0 || view.LengthBytes == 0 || view.LengthBytes > (ulong)maximumBytes ||
                (view.OffsetBytes | view.LengthBytes) % sizeof(uint) != 0 ||
                view.OffsetBytes > ulong.MaxValue - view.LengthBytes)
            {
                throw new InvalidDataException("Invalid canonical buffer region.");
            }

            ordered[index] = (view, index);
        }

        Array.Sort(ordered, static (left, right) =>
        {
            var comparison = left.View.BackingIdentity.CompareTo(right.View.BackingIdentity);
            return comparison != 0 ? comparison : left.View.OffsetBytes.CompareTo(right.View.OffsetBytes);
        });

        var segments = new List<NativeBufferSegment>();
        ulong identity = 0, start = 0, end = 0;
        var words = 0;
        foreach (var item in ordered)
        {
            var view = item.View;
            if (identity != view.BackingIdentity || view.OffsetBytes > end)
            {
                if (identity != 0)
                {
                    segments.Add(new NativeBufferSegment(identity, start, end - start, words));
                    words = checked(words + (int)((end - start) / sizeof(uint)));
                }

                identity = view.BackingIdentity;
                start = view.OffsetBytes;
                end = view.OffsetBytes + view.LengthBytes;
            }
            else
            {
                end = Math.Max(end, view.OffsetBytes + view.LengthBytes);
            }

            if (end - start > (ulong)(maximumBytes - words * sizeof(uint)))
            {
                throw new InvalidDataException("Canonical buffer arena exceeds its byte budget.");
            }

            bindings[item.Index] = new IntegerWorkgroupBuffer(
                checked(words + (int)((view.OffsetBytes - start) / sizeof(uint))),
                checked((int)(view.LengthBytes / sizeof(uint))), view.NativeStride, view.Writable);
        }

        segments.Add(new NativeBufferSegment(identity, start, end - start, words));
        words = checked(words + (int)((end - start) / sizeof(uint)));
        return new NativeBufferArena(bindings, segments.ToArray(), table, words);
    }

    private static NativeBufferDescriptor[] PrepareDescriptors(ReadOnlySpan<NativeBufferDescriptor> descriptors,
        int viewCount)
    {
        var table = descriptors.ToArray();

        foreach (var descriptor in table)
        {
            if (descriptor.TableAddress == 0 || ((descriptor.TableAddress | descriptor.ByteOffset) & (sizeof(uint) - 1)) != 0 ||
                descriptor.ByteOffset > ulong.MaxValue - descriptor.TableAddress ||
                descriptor.Address > ulong.MaxValue - NativeWorkgroupImageTable.BufferDescriptorBytes ||
                (uint)descriptor.ViewIndex >= (uint)viewCount)
            {
                throw new InvalidDataException("Invalid native buffer descriptor location.");
            }
        }

        Array.Sort(table, static (left, right) => left.Address.CompareTo(right.Address));

        for (var index = 1; index < table.Length; index++)
        {
            if (table[index].Address - table[index - 1].Address < NativeWorkgroupImageTable.BufferDescriptorBytes)
            {
                throw new InvalidDataException("Ambiguous native buffer descriptor location.");
            }
        }

        return table;
    }
}
