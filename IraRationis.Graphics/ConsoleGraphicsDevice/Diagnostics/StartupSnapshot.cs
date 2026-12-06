// /*
//  * @file StartupSnapshot.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Diagnostics\StartupSnapshot.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using IraRationis.Graphics.Diagnostics.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    // Observational only. Independent atomic reads are not a transactional snapshot.
    public static StartupGraphicsSnapshot CaptureStartupGraphics()
    {
        return new StartupGraphicsSnapshot(
            Draws: Interlocked.Read(location: ref _draws),
            Dispatches: Interlocked.Read(location: ref _dispatches),
            PresentAttempts: Interlocked.Read(location: ref _presentAttempts),
            PresentSuccesses: Interlocked.Read(location: ref _presentSuccesses),
            FenceWaits: Interlocked.Read(location: ref FenceWaits),
            GuestWaits: Interlocked.Read(location: ref _guestWaits));
    }
}
