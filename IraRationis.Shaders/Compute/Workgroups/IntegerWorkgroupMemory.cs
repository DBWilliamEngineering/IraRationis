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
    private readonly Span<uint> _local;
    private readonly Span<ulong> _localInitialized;

    public IntegerWorkgroupMemory(Span<uint> words, Span<ulong> written, ReadOnlySpan<IntegerWorkgroupBuffer> buffers,
        Span<uint> local, Span<ulong> localInitialized)
    {
        _words = words;
        _written = written;
        _buffers = buffers;
        _local = local;
        _localInitialized = localInitialized;
    }

    public uint ReadDescriptor(ulong table, uint offset)
    {
        if (table != DescriptorTable || offset % DescriptorSpacing != 0
                                     || offset / DescriptorSpacing >= _buffers.Length)
        {
            throw new InvalidDataException($"Workgroup descriptor table access at 0x{table:X}+0x{offset:X}.");
        }

        return offset / DescriptorSpacing + 1;
    }

    public int ResolveBuffer(uint descriptor, ulong offset, uint index, bool indexed, int count, bool write)
    {
        if (descriptor == 0 || descriptor > _buffers.Length)
        {
            throw new InvalidDataException($"Workgroup descriptor {descriptor} is outside the bound table.");
        }

        var buffer = _buffers[(int)descriptor - 1];

        if (indexed)
        {
            offset += (ulong)index * buffer.Stride;
        }

        var first = offset / sizeof(uint);

        if ((write && !buffer.Writable) || (indexed && buffer.Stride == 0) || offset % sizeof(uint) != 0 ||
            first + (uint)count > (uint)buffer.Words)
        {
            throw new InvalidDataException(
                $"Workgroup descriptor {descriptor} rejected {count} dwords at 0x{offset:X}.");
        }

        return buffer.Start + (int)first;
    }

    public uint ReadBuffer(int index)
    {
        return _words[index];
    }

    public void WriteBuffer(int index, uint value)
    {
        _words[index] = value;
        _written[index / BitsPerWord] |= 1UL << (index % BitsPerWord);
    }

    public uint ReadLocal(uint address)
    {
        var index = LocalIndex(address);

        if ((_localInitialized[index / BitsPerWord] & (1UL << (index % BitsPerWord))) == 0)
        {
            throw new InvalidDataException($"Workgroup read uninitialized LDS at 0x{address:X}.");
        }

        return _local[index];
    }

    public void WriteLocal(uint address, uint value)
    {
        var index = LocalIndex(address);

        _local[index] = value;
        _localInitialized[index / BitsPerWord] |= 1UL << (index % BitsPerWord);
    }

    private int LocalIndex(uint address)
    {
        if (address % sizeof(uint) != 0 || address / sizeof(uint) >= _local.Length)
        {
            throw new InvalidDataException($"Workgroup LDS address 0x{address:X} is outside the declared allocation.");
        }

        return (int)(address / sizeof(uint));
    }
}
