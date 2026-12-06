// /*
//  * @file LinearCopyPlan.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\Models\LinearCopyPlan.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Textures.Models;

internal readonly record struct LinearCopyPlan(
    ulong Source,
    ulong Destination,
    ulong SourcePitch,
    ulong DestinationPitch,
    int RowBytes,
    int Rows);
