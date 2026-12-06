// /*
//  * @file GameInputRegistration.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Input\Models\GameInputRegistration.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.HLE.Input.Models;

internal sealed record GameInputRegistration(
    ulong Token,
    nint Device,
    uint Kind,
    uint Status,
    nint Context,
    nint Callback);
