// /*
//  * @file NativeWorkgroupImageTable.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\NativeWorkgroupImageTable.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file NativeWorkgroupImageTable.cs
 * @description Resolves complete immutable image descriptors by scalar address and by register payload.
 * @author Damon William
 * @date 2026-12-05
 * @details Image bindings come from caller-owned evidence. The reference never dereferences the descriptor address.
 */

using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace IraRationis.Shaders.Compute.Workgroups;

public sealed class NativeWorkgroupImageTable
{
    internal const int DescriptorWords = 8;

    internal const int BufferDescriptorWords = 4;

    internal const uint BufferDescriptorBytes = BufferDescriptorWords * sizeof(uint);

    private const int MaximumBindings = 4096;

    private const uint DescriptorBytes = DescriptorWords * sizeof(uint);

    private readonly Dictionary<ulong, Vector256<uint>> _addresses;

    private readonly Dictionary<Vector256<uint>, NativeWorkgroupImage> _images;

    private readonly ulong[] _orderedAddresses;

    public NativeWorkgroupImageTable(
        ReadOnlySpan<NativeWorkgroupImageBinding> bindings)
    {
        if (bindings.IsEmpty || bindings.Length > MaximumBindings)
        {
            throw new ArgumentException(
                message: "Reference image descriptor count exceeds its budget.",
                paramName: nameof(bindings));
        }

        _addresses = new Dictionary<ulong, Vector256<uint>>(capacity: bindings.Length);
        _images = new Dictionary<Vector256<uint>, NativeWorkgroupImage>(capacity: bindings.Length);
        _orderedAddresses = new ulong[bindings.Length];
        var index = 0;

        foreach (var binding in bindings)
        {
            var words = binding.Descriptor.Span;

            if (binding.Address == 0
                || binding.Address % sizeof(uint) != 0
                || binding.Address > ulong.MaxValue - DescriptorBytes
                || binding.Image is null
                || words.Length != DescriptorWords
                || words.IndexOfAnyExcept(value: 0U) < 0
                || IsSyntheticView(words: words[..BufferDescriptorWords])
                || IsSyntheticView(words: words[BufferDescriptorWords..]))
            {
                throw new ArgumentException(
                    message: "Invalid reference image descriptor address or payload.",
                    paramName: nameof(bindings));
            }

            var key = ReadKey(words: words);

            if (!_addresses.TryAdd(
                    key: binding.Address,
                    value: key)
                || (!_images.TryAdd(
                        key: key,
                        value: binding.Image)
                    && !ReferenceEquals(
                        objA: _images[key: key],
                        objB: binding.Image)))
            {
                throw new ArgumentException(
                    message: "Ambiguous reference image descriptor.",
                    paramName: nameof(bindings));
            }

            _orderedAddresses[index++] = binding.Address;
        }

        Array.Sort(array: _orderedAddresses);

        for (var current = 1; current < _orderedAddresses.Length; current++)
        {
            if (_orderedAddresses[current] - _orderedAddresses[current - 1] < DescriptorBytes)
            {
                throw new ArgumentException(
                    message: "Reference image descriptors overlap.",
                    paramName: nameof(bindings));
            }
        }
    }

    internal void RequireDisjointBuffers(
        ReadOnlySpan<NativeBufferDescriptor> buffers,
        int viewCount)
    {
        var bufferIndex = 0;

        // Both layouts are sorted. This checks descriptor bytes in O(i + b).
        foreach (var address in _orderedAddresses)
        {
            if (buffers.IsEmpty)
            {
                const uint baseAddress = NativeBufferWorkgroupProgram.DescriptorTableAddress;
                var denseEnd = baseAddress + (uint)(viewCount * NativeBufferWorkgroupProgram.DescriptorTableStride);

                if (address < denseEnd && address + DescriptorBytes > baseAddress)
                {
                    throw new InvalidDataException(message: "Reference image intersects the synthetic buffer table.");
                }

                continue;
            }

            while (bufferIndex < buffers.Length
                   && buffers[index: bufferIndex].Address + BufferDescriptorBytes <= address)
            {
                bufferIndex++;
            }

            if (bufferIndex < buffers.Length && buffers[index: bufferIndex].Address < address + DescriptorBytes)
            {
                throw new InvalidDataException(message: "Reference buffer and image descriptor extents overlap.");
            }
        }
    }

    internal void Load(
        ulong address,
        Span<uint> destination)
    {
        if (!_addresses.TryGetValue(
                key: address,
                value: out var descriptor))
        {
            throw new InvalidDataException(message: $"Unbound eight-word descriptor at 0x{address:X}.");
        }

        descriptor.CopyTo(destination: destination);
    }

    internal NativeWorkgroupImage Resolve(
        ReadOnlySpan<uint> descriptor)
    {
        if (_images.TryGetValue(
                key: ReadKey(words: descriptor),
                value: out var image))
        {
            return image;
        }

        throw new InvalidDataException(message: "Image registers do not match a staged descriptor.");
    }

    internal static bool IsBufferKey(
        ReadOnlySpan<uint> words)
    {
        return words[1..]
                .IndexOfAnyExcept(value: 0U)
            < 0;
    }

    private static bool IsSyntheticView(
        ReadOnlySpan<uint> words)
    {
        return words[index: 0] is > 0 and <= NativeBufferArena.MaximumViews && IsBufferKey(words: words);
    }

    private static Vector256<uint> ReadKey(
        ReadOnlySpan<uint> words)
    {
        return MemoryMarshal.Read<Vector256<uint>>(source: MemoryMarshal.AsBytes(span: words));
    }
}
