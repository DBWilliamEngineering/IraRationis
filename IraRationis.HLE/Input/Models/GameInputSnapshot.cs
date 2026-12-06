// /*
//  * @file GameInputSnapshot.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Input\Models\GameInputSnapshot.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using GameInput = IraRationis.HLE.Input.GameInputModule.GameInputModule;

namespace IraRationis.HLE.Input.Models;

internal sealed record GameInputSnapshot(
    int Index,
    ulong Sequence,
    ulong Timestamp,
    GameInputPadState? Pad,
    GameInputKeyState[] Keys)
{
    public uint Kind
    {
        get
        {
            return Index == GameInput.Keyboard
                ? GameInput.KeyboardKind
                : GameInput.GamepadKind;
        }
    }
}
