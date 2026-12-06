// /*
//  * @file MeshNativeBindingPlan.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Mesh\MeshNativeBindingPlan.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Shaders.Mesh;

/// <summary>Binding plan for the existing verified decoration shader pair only.</summary>
public sealed record MeshNativeBindingPlan(
    uint TableSlot,
    ulong MaterialOffset,
    ulong GeometryOffset,
    ulong TextureOffset,
    ulong ConstantOffset,
    uint RootSrvSlot)
{
    public static bool TryCreate(
        ReadOnlySpan<NativeResourceBinding> resources,
        out MeshNativeBindingPlan? plan)
    {
        plan = null;

        if (!NativeBindingMetadata.TryFindUnique(
                bindings: resources,
                kind: 0,
                register: 149,
                rootKind: 3,
                result: out var material)
            || !NativeBindingMetadata.TryFindUnique(
                bindings: resources,
                kind: 0,
                register: 81,
                rootKind: 3,
                result: out var geometry)
            || !NativeBindingMetadata.TryFindUnique(
                bindings: resources,
                kind: 0,
                register: 154,
                rootKind: 3,
                result: out var texture)
            || !NativeBindingMetadata.TryFindUnique(
                bindings: resources,
                kind: 2,
                register: 21,
                rootKind: 3,
                result: out var constant)
            || !NativeBindingMetadata.TryFindUnique(
                bindings: resources,
                kind: 0,
                register: 0,
                rootKind: 1,
                result: out var root)
            || material.ShapeOrStride != 304
            || geometry.ShapeOrStride != 1
            || texture.ShapeOrStride != 4
            || material.DescriptorDwords != 4
            || geometry.DescriptorDwords != 4
            || texture.DescriptorDwords != 8
            || constant.DescriptorDwords != 4
            || root.DescriptorDwords != 4
            || material.Slot != geometry.Slot
            || material.Slot != texture.Slot
            || material.Slot != constant.Slot
            || material.UserData != geometry.UserData
            || material.UserData != texture.UserData
            || material.UserData != constant.UserData
            || root.Slot == material.Slot
            || !material.TryGetTableByteOffset(offset: out var materialOffset)
            || !geometry.TryGetTableByteOffset(offset: out var geometryOffset)
            || !texture.TryGetTableByteOffset(offset: out var textureOffset)
            || !constant.TryGetTableByteOffset(offset: out var constantOffset))
        {
            return false;
        }

        // IRX's currently supported guest view heap uses a 32-byte stride even for CBVs.
        // Different table offsets are allowed only when they name separate aligned slots.
        ulong[] offsets = [materialOffset, geometryOffset, textureOffset, constantOffset];

        if (offsets.Any(predicate: static offset => (offset & 31UL) != 0)
            || offsets
                .Distinct()
                .Count()
            != offsets.Length)
        {
            return false;
        }

        plan = new MeshNativeBindingPlan(
            TableSlot: material.Slot,
            MaterialOffset: materialOffset,
            GeometryOffset: geometryOffset,
            TextureOffset: textureOffset,
            ConstantOffset: constantOffset,
            RootSrvSlot: root.Slot);

        return true;
    }
}
