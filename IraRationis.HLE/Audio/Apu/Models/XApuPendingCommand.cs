// /*
//  * @file XApuPendingCommand.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Apu\Models\XApuPendingCommand.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.HLE.Audio.Apu.Models;

// A command descriptor belongs to the FIFO, not to the guest's transient stack.
// The payload addresses refer to connection-owned memory and must remain valid
// until the corresponding completion, as required by the experimental mode.
internal readonly record struct XApuPendingCommand(
    XApuCommandId Id,
    XApuActivateCommand Activation,
    XApuProcessCommand Process);
