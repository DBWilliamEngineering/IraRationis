// SPDX-License-Identifier: GPL-3.0-or-later

namespace IraRationis.Shaders.Native.Models;

/// <summary>Console-native binding coordinates, not Windows root signature coordinates.</summary>
public readonly record struct NativeResourceBinding(
    uint Kind,
    uint RootKind,
    uint TableDword,
    uint Register,
    uint ShapeOrStride,
    byte DescriptorDwords,
    byte UserData,
    byte Slot)
{
    public bool TryGetTableByteOffset(out ulong offset)
    {
        offset = 0;

        if (RootKind != 3 || DescriptorDwords is not (4 or 8))
        {
            return false;
        }

        offset = (ulong)TableDword * sizeof(uint);

        return true;
    }
}
