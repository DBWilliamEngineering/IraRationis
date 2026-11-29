// SPDX-License-Identifier: GPL-3.0-or-later

using IraRationis.Graphics.Resources.Models;

namespace IraRationis.Graphics.Commands.Models;

internal readonly record struct RecordedTargetView(
    nint Resource,
    long ResourceGeneration,
    nint HostResource,
    nuint CpuHandle,
    uint Format,
    RenderTargetClearView ColorView,
    bool ClearOnly);
