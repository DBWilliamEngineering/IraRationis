// SPDX-License-Identifier: GPL-3.0-or-later

namespace IraRationis.HLE.Audio.Apu.Models;

// A command descriptor belongs to the FIFO, not to the guest's transient stack.
// The payload addresses refer to connection-owned memory and must remain valid
// until the corresponding completion, as required by the experimental mode.
internal readonly record struct XApuPendingCommand(XApuCommandId Id, XApuActivateCommand Activation,
    XApuProcessCommand Process);
