// /*
//  * @file PageMappingRun.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\Models\PageMappingRun.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Resources.Models;

internal readonly record struct PageMappingRun(
    uint Kind,
    ulong Destination,
    ulong Source,
    ulong Bytes);
