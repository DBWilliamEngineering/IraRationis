// /*
//  * @file GameInputKeyState.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Input\Models\GameInputKeyState.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Input.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal readonly record struct GameInputKeyState(
    uint ScanCode,
    uint CodePoint,
    byte VirtualKey,
    byte DeadKey);
