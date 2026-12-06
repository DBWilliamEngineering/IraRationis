// /*
//  * @file GameInputDeviceInfo.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Input\Models\GameInputDeviceInfo.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Input.Models;

[StructLayout(
    layoutKind: LayoutKind.Explicit,
    Size = 320)]
internal unsafe struct GameInputDeviceInfo
{
    [FieldOffset(offset: 0)] public uint Size;

    [FieldOffset(offset: 32)] public fixed byte Id[32];

    [FieldOffset(offset: 64)] public fixed byte RootId[32];

    [FieldOffset(offset: 104)] public uint SupportedInput;

    [FieldOffset(offset: 108)] public uint RumbleMotors;
}
