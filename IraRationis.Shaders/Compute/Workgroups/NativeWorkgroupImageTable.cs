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

    public NativeWorkgroupImageTable(ReadOnlySpan<NativeWorkgroupImageBinding> bindings)
    {
        if (bindings.IsEmpty || bindings.Length > MaximumBindings)
        {
            throw new ArgumentException("Reference image descriptor count exceeds its budget.", nameof(bindings));
        }

        _addresses = new(bindings.Length);
        _images = new(bindings.Length);
        _orderedAddresses = new ulong[bindings.Length];
        var index = 0;

        foreach (var binding in bindings)
        {
            var words = binding.Descriptor.Span;

            if (binding.Address == 0 || binding.Address % sizeof(uint) != 0 ||
                binding.Address > ulong.MaxValue - DescriptorBytes || binding.Image is null ||
                words.Length != DescriptorWords || words.IndexOfAnyExcept(0U) < 0 ||
                IsSyntheticView(words[..BufferDescriptorWords]) ||
                IsSyntheticView(words[BufferDescriptorWords..]))
            {
                throw new ArgumentException("Invalid reference image descriptor address or payload.", nameof(bindings));
            }

            var key = ReadKey(words);

            if (!_addresses.TryAdd(binding.Address, key) ||
                (!_images.TryAdd(key, binding.Image) && !ReferenceEquals(_images[key], binding.Image)))
            {
                throw new ArgumentException("Ambiguous reference image descriptor.", nameof(bindings));
            }

            _orderedAddresses[index++] = binding.Address;
        }

        Array.Sort(_orderedAddresses);

        for (var current = 1; current < _orderedAddresses.Length; current++)
        {
            if (_orderedAddresses[current] - _orderedAddresses[current - 1] < DescriptorBytes)
            {
                throw new ArgumentException("Reference image descriptors overlap.", nameof(bindings));
            }
        }
    }

    internal void RequireDisjointBuffers(ReadOnlySpan<NativeBufferDescriptor> buffers, int viewCount)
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
                    throw new InvalidDataException("Reference image intersects the synthetic buffer table.");
                }

                continue;
            }

            while (bufferIndex < buffers.Length && buffers[bufferIndex].Address + BufferDescriptorBytes <= address)
            {
                bufferIndex++;
            }

            if (bufferIndex < buffers.Length && buffers[bufferIndex].Address < address + DescriptorBytes)
            {
                throw new InvalidDataException("Reference buffer and image descriptor extents overlap.");
            }
        }
    }

    internal void Load(ulong address, Span<uint> destination)
    {
        if (!_addresses.TryGetValue(address, out var descriptor))
        {
            throw new InvalidDataException($"Unbound eight-word descriptor at 0x{address:X}.");
        }

        descriptor.CopyTo(destination);
    }

    internal NativeWorkgroupImage Resolve(ReadOnlySpan<uint> descriptor)
    {
        if (_images.TryGetValue(ReadKey(descriptor), out var image))
        {
            return image;
        }

        throw new InvalidDataException("Image registers do not match a staged descriptor.");
    }

    internal static bool IsBufferKey(ReadOnlySpan<uint> words)
    {
        return words[1..].IndexOfAnyExcept(0U) < 0;
    }

    private static bool IsSyntheticView(ReadOnlySpan<uint> words)
    {
        return words[0] is > 0 and <= NativeBufferArena.MaximumViews && IsBufferKey(words);
    }

    private static Vector256<uint> ReadKey(ReadOnlySpan<uint> words)
    {
        return MemoryMarshal.Read<Vector256<uint>>(MemoryMarshal.AsBytes(words));
    }
}
