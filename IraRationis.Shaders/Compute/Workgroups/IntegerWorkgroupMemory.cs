// /*
//  * @file IntegerWorkgroupMemory.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\IntegerWorkgroupMemory.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file IntegerWorkgroupMemory.cs
 * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Shaders.Compute.Workgroups;

internal readonly ref struct IntegerWorkgroupMemory
{
    private const int BitsPerWord = sizeof(ulong) * 8;

    private const uint DescriptorSpacing = 32;

    public const uint DescriptorTable = 0x1000;

    private readonly Span<uint> _words;

    private readonly Span<ulong> _written;

    private readonly ReadOnlySpan<IntegerWorkgroupBuffer> _buffers;

    private readonly ReadOnlySpan<NativeBufferDescriptor> _descriptors;

    private readonly Dictionary<int, uint>? _pending;

    private readonly NativeWorkgroupImageTable? _images;

    private readonly Span<uint> _local;

    private readonly Span<ulong> _localInitialized;

    public IntegerWorkgroupMemory(
        Span<uint> words,
        Span<ulong> written,
        ReadOnlySpan<IntegerWorkgroupBuffer> buffers,
        Span<uint> local,
        Span<ulong> localInitialized,
        ReadOnlySpan<NativeBufferDescriptor> descriptors,
        Dictionary<int, uint>? pending,
        NativeWorkgroupImageTable? images)
    {
        _words = words;
        _written = written;
        _buffers = buffers;
        _descriptors = descriptors;
        _pending = pending;
        _images = images;
        _local = local;
        _localInitialized = localInitialized;
    }

    public uint ReadDescriptor(
        ulong table,
        uint offset)
    {
        if (!_descriptors.IsEmpty)
        {
            return FindExplicitDescriptor(
                table: table,
                offset: offset);
        }

        if (table != DescriptorTable
            || offset % DescriptorSpacing != 0
            || offset / DescriptorSpacing >= _buffers.Length)
        {
            throw new InvalidDataException(message: $"Workgroup descriptor table access at 0x{table:X}+0x{offset:X}.");
        }

        return offset / DescriptorSpacing + 1;
    }

    private uint FindExplicitDescriptor(
        ulong table,
        uint offset)
    {
        if (table == 0 || offset > ulong.MaxValue - table)
        {
            throw new InvalidDataException(message: "Native workgroup descriptor address exceeds its address space.");
        }

        // One search is O(log d) for d declared bindings. Neither table memory nor its holes are read.
        var address = table + offset;
        var lower = 0;
        var upper = _descriptors.Length;

        while (lower < upper)
        {
            var middle = lower + (upper - lower) / 2;
            var descriptor = _descriptors[index: middle];
            var comparison = descriptor.Address.CompareTo(value: address);

            if (comparison == 0)
            {
                return (uint)descriptor.ViewIndex + 1;
            }

            if (comparison < 0)
            {
                lower = middle + 1;
            }
            else
            {
                upper = middle;
            }
        }

        throw new InvalidDataException(message: $"Unbound native workgroup descriptor at 0x{table:X}+0x{offset:X}.");
    }

    public int ResolveBuffer(
        uint descriptor,
        ulong offset,
        uint index,
        bool indexed,
        int count,
        bool write)
    {
        if (descriptor == 0 || descriptor > _buffers.Length)
        {
            throw new InvalidDataException(message: $"Workgroup descriptor {descriptor} is outside the bound table.");
        }

        var buffer = _buffers[index: (int)descriptor - 1];
        var bytes = (ulong)buffer.Words * sizeof(uint);

        var displacement = indexed
            ? (ulong)index * buffer.Stride
            : 0UL;

        if (buffer.Start < 0
            || buffer.Words <= 0
            || buffer.Start > _words.Length
            || buffer.Words > _words.Length - buffer.Start
            || count <= 0
            || (write && !buffer.Writable)
            || (indexed && buffer.Stride == 0)
            || offset > bytes
            || displacement > bytes - offset)
        {
            throw new InvalidDataException(
                message: $"Workgroup descriptor {descriptor} has invalid extent, access or address.");
        }

        offset += displacement;

        if (offset % sizeof(uint) != 0 || (ulong)count * sizeof(uint) > bytes - offset)
        {
            throw new InvalidDataException(
                message: $"Workgroup descriptor {descriptor} rejected {count} dwords at 0x{offset:X}.");
        }

        return buffer.Start + (int)(offset / sizeof(uint));
    }

    internal uint BufferKey(
        ReadOnlySpan<uint> words)
    {
        if (_images is not null && !NativeWorkgroupImageTable.IsBufferKey(words: words))
        {
            throw new InvalidDataException(message: "Resource registers do not contain a reference buffer key.");
        }

        return words[index: 0];
    }

    internal void LoadImageDescriptor(
        ulong table,
        uint offset,
        scoped Span<uint> destination)
    {
        if (_images is null || table == 0 || offset > ulong.MaxValue - table)
        {
            throw new InvalidDataException(message: "An eight-word load requires an explicit image descriptor table.");
        }

        _images.Load(
            address: table + offset,
            destination: destination);
    }

    internal NativeWorkgroupImage ResolveImage(
        scoped ReadOnlySpan<uint> descriptor)
    {
        return (_images ?? throw new InvalidDataException(message: "Image execution requires staged descriptors."))
            .Resolve(descriptor: descriptor);
    }

    public uint ReadBuffer(
        int index)
    {
        return _pending is { } pending
            && pending.TryGetValue(
                key: index,
                value: out var staged)
                ? staged
                : _words[index: index];
    }

    public void WriteBuffer(
        int index,
        uint value)
    {
        if (_pending is { } pending)
        {
            pending[key: index] = value;

            return;
        }

        _words[index: index] = value;
        _written[index: index / BitsPerWord] |= 1UL << (index % BitsPerWord);
    }

    public uint ReadLocal(
        uint address)
    {
        var index = LocalIndex(address: address);

        if ((_localInitialized[index: index / BitsPerWord] & (1UL << (index % BitsPerWord))) == 0)
        {
            throw new InvalidDataException(message: $"Workgroup read uninitialized LDS at 0x{address:X}.");
        }

        return _local[index: index];
    }

    public void WriteLocal(
        uint address,
        uint value)
    {
        var index = LocalIndex(address: address);

        _local[index: index] = value;
        _localInitialized[index: index / BitsPerWord] |= 1UL << (index % BitsPerWord);
    }

    private int LocalIndex(
        uint address)
    {
        if (address % sizeof(uint) != 0 || address / sizeof(uint) >= _local.Length)
        {
            throw new InvalidDataException(
                message: $"Workgroup LDS address 0x{address:X} is outside the declared allocation.");
        }

        return (int)(address / sizeof(uint));
    }
}
