// /*
//  * @file GameInputPadState.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Input\Models\GameInputPadState.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Input.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
public record struct GameInputPadState(
    uint Buttons,
    float LeftTrigger,
    float RightTrigger,
    float LeftX,
    float LeftY,
    float RightX,
    float RightY);
