// /*
//  * @file SwapChainFrameSlot.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Presentation\Models\SwapChainFrameSlot.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Presentation.Models;

internal sealed class SwapChainFrameSlot
{
    public nint Buffer, Allocator, List, Source;

    public ulong FenceValue;
}
