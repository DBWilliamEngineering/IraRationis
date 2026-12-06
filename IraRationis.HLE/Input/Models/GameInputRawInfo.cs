// /*
//  * @file GameInputRawInfo.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Input\Models\GameInputRawInfo.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Input.Models;

[StructLayout(
    layoutKind: LayoutKind.Explicit,
    Size = 32)]
internal struct GameInputRawInfo
{
    [FieldOffset(offset: 0)] public uint Size;

    [FieldOffset(offset: 4)] public uint Type;

    [FieldOffset(offset: 8)] public uint Vendor;

    [FieldOffset(offset: 12)] public uint Product;

    [FieldOffset(offset: 20)] public ushort UsagePage;

    [FieldOffset(offset: 22)] public ushort Usage;
}
