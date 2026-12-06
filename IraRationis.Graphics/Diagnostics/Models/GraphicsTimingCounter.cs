// /*
//  * @file GraphicsTimingCounter.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Diagnostics\Models\GraphicsTimingCounter.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Diagnostics.Models;

internal sealed class GraphicsTimingCounter
{
    public long Active;

    public long Calls;

    public long Maximum;

    public long PreviousCalls;

    public long PreviousTicks;

    public long Slow;

    public long Ticks;
}
