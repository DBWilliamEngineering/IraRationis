// /*
//  * @file NativeBindingContracts.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Native\NativeBindingContracts.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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
            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: bytes.AsSpan(start: index * 4),
                value: words[index]);
        }

        var bindings = NativeBindingMetadata.ReadArchiveResources(table: bytes);

        if (!MeshNativeBindingPlan.TryCreate(
                resources: bindings,
                plan: out var plan)
            || plan
            != new MeshNativeBindingPlan(
                TableSlot: 1,
                MaterialOffset: 0,
                GeometryOffset: 32,
                TextureOffset: 64,
                ConstantOffset: 96,
                RootSrvSlot: 3))
        {
            throw new InvalidOperationException(message: "Native mesh table binding contract failed.");
        }

        bindings[1] = bindings[1] with { TableDword = 0 };

        if (MeshNativeBindingPlan.TryCreate(
                resources: bindings,
                plan: out var _))
        {
            throw new InvalidOperationException(message: "Overlapping mesh bindings admitted.");
        }

        // Graphics metadata record version 2, one resource followed by identity.
        Span<byte> cached = stackalloc byte[80];
        cached.Clear();

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: cached,
            value: 2);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: cached[4..],
            value: 68);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: cached[8..],
            value: 64);

        cached[index: 12] = 0x40;
        cached[index: 14] = 1;
        cached[index: 16] = 0x41;

        bytes
            .AsSpan(
                start: 0,
                length: 20)
            .CopyTo(destination: cached[20..]);

        cached[index: 48] = 0x43;

        var decoded = NativeBindingMetadata.ReadCachedResources(
            metadata: cached,
            codeBytes: 256);

        if (decoded.Length != 1 || decoded[0] != bindings[0])
        {
            throw new InvalidOperationException(message: "Cached and archive binding metadata disagreement.");
        }

        cached[index: 14] = 2;

        try
        {
            _ = NativeBindingMetadata.ReadCachedResources(
                metadata: cached,
                codeBytes: 256);
        }
        catch (InvalidDataException)
        {
            Console.WriteLine(
                value: "Native archive/cached resource binding and mesh offset contracts passed (CPU only).");

            return;
        }

        throw new InvalidOperationException(message: "Malformed cached binding count accepted.");
    }

    private static void VerifyTextureBlockBindings()
    {
        // Authored metadata fixtures: no title code or captured resource data.
        NativeResourceBinding[] bindings =
        [
            new(
                Kind: 0,
                RootKind: 3,
                TableDword: 0,
                Register: 71,
                ShapeOrStride: 4,
                DescriptorDwords: 8,
                UserData: 4,
                Slot: 0),
            new(
                Kind: 1,
                RootKind: 4,
                TableDword: 0,
                Register: 0,
                ShapeOrStride: 0,
                DescriptorDwords: 4,
                UserData: 0,
                Slot: 0),
            new(
                Kind: 3,
                RootKind: 3,
                TableDword: 8,
                Register: 7,
                ShapeOrStride: 4,
                DescriptorDwords: 8,
                UserData: 4,
                Slot: 0),
            new(
                Kind: 2,
                RootKind: 3,
                TableDword: 16,
                Register: 5,
                ShapeOrStride: 0,
                DescriptorDwords: 4,
                UserData: 4,
                Slot: 0)
        ];

        if (!NativeTextureBlockLayout.TryReadBindings(
                bindings: bindings,
                layout: out var legacy,
                outputRegister: out var register)
            || legacy
            != new NativeTextureBlockLayout(
                InputOffset: 0,
                OutputOffset: 32,
                ConstantsOffset: 64)
            || !legacy.IsLegacyLayout
            || register != 7)
        {
            throw new InvalidOperationException(message: "Original image-to-block metadata contract failed.");
        }

        bindings[3] = bindings[3] with { TableDword = 24 };

        if (!NativeTextureBlockLayout.TryReadBindings(
                bindings: bindings,
                layout: out var extended,
                outputRegister: out register)
            || extended
            != new NativeTextureBlockLayout(
                InputOffset: 0,
                OutputOffset: 32,
                ConstantsOffset: 96)
            || extended.IsLegacyLayout
            || register != 7)
        {
            throw new InvalidOperationException(message: "Extended image-to-block metadata contract failed.");
        }

        bindings[2] = bindings[2] with { Register = 6, TableDword = 16 };

        if (!NativeTextureBlockLayout.TryReadBindings(
                bindings: bindings,
                layout: out var narrow,
                outputRegister: out register)
            || narrow
            != new NativeTextureBlockLayout(
                InputOffset: 0,
                OutputOffset: 64,
                ConstantsOffset: 96)
            || narrow.IsLegacyLayout
            || register != 6)
        {
            throw new InvalidOperationException(message: "Alternate UAV image-to-block metadata contract failed.");
        }

        Array.Reverse(array: bindings);

        if (!NativeTextureBlockLayout.TryReadBindings(
                bindings: bindings,
                layout: out var reordered,
                outputRegister: out register)
            || reordered != narrow
            || register != 6)
        {
            throw new InvalidOperationException(message: "Image-to-block metadata depends on record order.");
        }

        Array.Reverse(array: bindings);
        var output = bindings[2];
        var constants = bindings[3];
        bindings[2] = output with { TableDword = 8 };
        ExpectTextureBlockRefused(bindings: bindings);
        bindings[2] = output with { DescriptorDwords = 4 };
        ExpectTextureBlockRefused(bindings: bindings);
        bindings[2] = output with { ShapeOrStride = 1 };
        ExpectTextureBlockRefused(bindings: bindings);
        bindings[2] = output with { Slot = 1 };
        ExpectTextureBlockRefused(bindings: bindings);
        bindings[2] = output with { UserData = 5 };
        ExpectTextureBlockRefused(bindings: bindings);
        bindings[2] = output;
        bindings[3] = constants with { TableDword = 16 };
        ExpectTextureBlockRefused(bindings: bindings);
        bindings[3] = output;
        ExpectTextureBlockRefused(bindings: bindings);
        bindings[3] = constants;
        bindings[1] = bindings[1] with { DescriptorDwords = 8 };
        ExpectTextureBlockRefused(bindings: bindings);

        ExpectTextureBlockRefused(
            bindings: bindings.AsSpan(
                start: 0,
                length: 3));

        Console.WriteLine(
            value: "Native image-to-block metadata candidates and strict legacy layout contracts passed (CPU only).");
    }

    private static void ExpectTextureBlockRefused(
        ReadOnlySpan<NativeResourceBinding> bindings)
    {
        if (NativeTextureBlockLayout.TryReadBindings(
                bindings: bindings,
                layout: out var layout,
                outputRegister: out var register)
            || layout != default
            || register != 0)
        {
            throw new InvalidOperationException(
                message: "Invalid image-to-block metadata accepted or leaked a binding plan.");
        }
    }
}
