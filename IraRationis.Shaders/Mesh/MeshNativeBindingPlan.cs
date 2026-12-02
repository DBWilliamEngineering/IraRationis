// SPDX-License-Identifier: GPL-3.0-or-later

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
    public static bool TryCreate(ReadOnlySpan<NativeResourceBinding> resources, out MeshNativeBindingPlan? plan)
    {
        plan = null;

        if (!NativeBindingMetadata.TryFindUnique(resources, 0, 149, 3, out var material) ||
            !NativeBindingMetadata.TryFindUnique(resources, 0, 81, 3, out var geometry) ||
            !NativeBindingMetadata.TryFindUnique(resources, 0, 154, 3, out var texture) ||
            !NativeBindingMetadata.TryFindUnique(resources, 2, 21, 3, out var constant) ||
            !NativeBindingMetadata.TryFindUnique(resources, 0, 0, 1, out var root) ||
            material.ShapeOrStride != 304 || geometry.ShapeOrStride != 1 || texture.ShapeOrStride != 4 ||
            material.DescriptorDwords != 4 || geometry.DescriptorDwords != 4 || texture.DescriptorDwords != 8 ||
            constant.DescriptorDwords != 4 || root.DescriptorDwords != 4 ||
            material.Slot != geometry.Slot || material.Slot != texture.Slot || material.Slot != constant.Slot ||
            material.UserData != geometry.UserData || material.UserData != texture.UserData ||
            material.UserData != constant.UserData || root.Slot == material.Slot ||
            !material.TryGetTableByteOffset(out var materialOffset) ||
            !geometry.TryGetTableByteOffset(out var geometryOffset) ||
            !texture.TryGetTableByteOffset(out var textureOffset) ||
            !constant.TryGetTableByteOffset(out var constantOffset))
        {
            return false;
        }

        // IRX's currently supported guest view heap uses a 32-byte stride even for CBVs.
        // Different table offsets are allowed only when they name separate aligned slots.
        ulong[] offsets = [materialOffset, geometryOffset, textureOffset, constantOffset];

        if (offsets.Any(static offset => (offset & 31UL) != 0) || offsets.Distinct().Count() != offsets.Length)
        {
            return false;
        }

        plan = new MeshNativeBindingPlan(material.Slot, materialOffset, geometryOffset,
            textureOffset, constantOffset, root.Slot);

        return true;
    }
}
