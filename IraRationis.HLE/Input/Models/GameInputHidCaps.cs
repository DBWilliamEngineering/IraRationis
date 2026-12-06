// /*
//  * @file GameInputHidCaps.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Input\Models\GameInputHidCaps.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Input.Models;

[StructLayout(
    layoutKind: LayoutKind.Explicit,
    Size = 64)]
internal struct GameInputHidCaps
{
    [FieldOffset(offset: 0)] public ushort Usage;

    [FieldOffset(offset: 2)] public ushort UsagePage;

    [FieldOffset(offset: 4)] public ushort InputReportBytes;
}
