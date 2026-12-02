// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using IraRationis.Shaders.Mesh;

namespace IraRationis.Shaders.Native;

internal static class NativeBindingContracts
{
    internal static void Verify()
    {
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
}
