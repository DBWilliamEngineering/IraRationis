// /*
//  * @file PhysicalPageView.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Memory\Models\PhysicalPageView.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.HLE.Memory.Models;

internal sealed record PhysicalPageView(
    ulong Size,
    PhysicalPageSlice Slice);
