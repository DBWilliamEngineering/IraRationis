// /*
//  * @file StartupGraphicsSnapshot.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Diagnostics\Models\StartupGraphicsSnapshot.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Diagnostics.Models;

public readonly record struct StartupGraphicsSnapshot(
    long Draws,
    long Dispatches,
    long PresentAttempts,
    long PresentSuccesses,
    long FenceWaits,
    long GuestWaits);
