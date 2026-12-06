// /*
//  * @file RecordedTargetView.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Commands\Models\RecordedTargetView.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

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
