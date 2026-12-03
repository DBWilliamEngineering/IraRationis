// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using IraRationis.Shaders.Mesh;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Shaders.Native;

internal static class NativeBindingContracts
{
    internal static void Verify()
    {
        VerifyTextureBlockBindings();

        uint[] words =
        [
            0x300, 0, 149, 304, 0x10904, 0x300, 8, 81, 1, 0x10904,
            0x300, 16, 154, 4, 0x10908, 0x302, 24, 21, 0, 0x10904, 0x100, 0, 0, 1, 0x30b04
        ];
        var bytes = new byte[words.Length * 4];

        for (var index = 0; index < words.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(index * 4), words[index]);
        }

        var bindings = NativeBindingMetadata.ReadArchiveResources(bytes);

        if (!MeshNativeBindingPlan.TryCreate(bindings, out var plan)
            || plan != new MeshNativeBindingPlan(1, 0, 32, 64, 96, 3))
        {
            throw new InvalidOperationException("Native mesh table binding contract failed.");
        }

        bindings[1] = bindings[1] with { TableDword = 0 };

        if (MeshNativeBindingPlan.TryCreate(bindings, out _))
        {
            throw new InvalidOperationException("Overlapping mesh bindings admitted.");
        }

        // Graphics metadata record version 2, one resource followed by identity.
        Span<byte> cached = stackalloc byte[80];
        cached.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(cached, 2);
        BinaryPrimitives.WriteUInt32LittleEndian(cached[4..], 68);
        BinaryPrimitives.WriteUInt32LittleEndian(cached[8..], 64);
        cached[12] = 0x40;
        cached[14] = 1;
        cached[16] = 0x41;
        bytes.AsSpan(0, 20).CopyTo(cached[20..]);
        cached[48] = 0x43;
        var decoded = NativeBindingMetadata.ReadCachedResources(cached, 256);

        if (decoded.Length != 1 || decoded[0] != bindings[0])
        {
            throw new InvalidOperationException("Cached and archive binding metadata disagreement.");
        }

        cached[14] = 2;

        try
        {
            _ = NativeBindingMetadata.ReadCachedResources(cached, 256);
        }
        catch (InvalidDataException)
        {
            Console.WriteLine("Native archive/cached resource binding and mesh offset contracts passed (CPU only).");

            return;
        }

        throw new InvalidOperationException("Malformed cached binding count accepted.");
    }

    private static void VerifyTextureBlockBindings()
    {
        // Authored metadata fixtures: no title code or captured resource data.
        NativeResourceBinding[] bindings =
        [
            new(0, 3, 0, 71, 4, 8, 4, 0),
            new(1, 4, 0, 0, 0, 4, 0, 0),
            new(3, 3, 8, 7, 4, 8, 4, 0),
            new(2, 3, 16, 5, 0, 4, 4, 0)
        ];

        if (!NativeTextureBlockLayout.TryReadBindings(bindings, out var legacy, out var register) ||
            legacy != new NativeTextureBlockLayout(0, 32, 64) || !legacy.IsLegacyLayout || register != 7)
        {
            throw new InvalidOperationException("Original image-to-block metadata contract failed.");
        }

        bindings[3] = bindings[3] with { TableDword = 24 };

        if (!NativeTextureBlockLayout.TryReadBindings(bindings, out var extended, out register) ||
            extended != new NativeTextureBlockLayout(0, 32, 96) || extended.IsLegacyLayout || register != 7)
        {
            throw new InvalidOperationException("Extended image-to-block metadata contract failed.");
        }

        bindings[2] = bindings[2] with { Register = 6, TableDword = 16 };

        if (!NativeTextureBlockLayout.TryReadBindings(bindings, out var narrow, out register) ||
            narrow != new NativeTextureBlockLayout(0, 64, 96) || narrow.IsLegacyLayout || register != 6)
        {
            throw new InvalidOperationException("Alternate UAV image-to-block metadata contract failed.");
        }

        Array.Reverse(bindings);

        if (!NativeTextureBlockLayout.TryReadBindings(bindings, out var reordered, out register) ||
            reordered != narrow || register != 6)
        {
            throw new InvalidOperationException("Image-to-block metadata depends on record order.");
        }

        Array.Reverse(bindings);
        var output = bindings[2];
        var constants = bindings[3];
        bindings[2] = output with { TableDword = 8 };
        ExpectTextureBlockRefused(bindings);
        bindings[2] = output with { DescriptorDwords = 4 };
        ExpectTextureBlockRefused(bindings);
        bindings[2] = output with { ShapeOrStride = 1 };
        ExpectTextureBlockRefused(bindings);
        bindings[2] = output with { Slot = 1 };
        ExpectTextureBlockRefused(bindings);
        bindings[2] = output with { UserData = 5 };
        ExpectTextureBlockRefused(bindings);
        bindings[2] = output;
        bindings[3] = constants with { TableDword = 16 };
        ExpectTextureBlockRefused(bindings);
        bindings[3] = output;
        ExpectTextureBlockRefused(bindings);
        bindings[3] = constants;
        bindings[1] = bindings[1] with { DescriptorDwords = 8 };
        ExpectTextureBlockRefused(bindings);
        ExpectTextureBlockRefused(bindings.AsSpan(0, 3));

        Console.WriteLine(
            "Native image-to-block metadata candidates and strict legacy layout contracts passed (CPU only).");
    }

    private static void ExpectTextureBlockRefused(ReadOnlySpan<NativeResourceBinding> bindings)
    {
        if (NativeTextureBlockLayout.TryReadBindings(bindings, out var layout, out var register) ||
            layout != default || register != 0)
        {
            throw new InvalidOperationException("Invalid image-to-block metadata accepted or leaked a binding plan.");
        }
    }
}
