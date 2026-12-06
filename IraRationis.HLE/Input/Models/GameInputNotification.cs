// /*
//  * @file GameInputNotification.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Input\Models\GameInputNotification.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.HLE.Input.Models;

internal sealed record GameInputNotification(
    GameInputRegistration Registration,
    int Index,
    ulong Timestamp,
    uint Current,
    uint Previous);
