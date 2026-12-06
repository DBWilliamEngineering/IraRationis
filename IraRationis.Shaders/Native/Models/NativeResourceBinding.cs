// /*
//  * @file NativeResourceBinding.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Native\Models\NativeResourceBinding.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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
    public bool TryGetTableByteOffset(
        out ulong offset)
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
