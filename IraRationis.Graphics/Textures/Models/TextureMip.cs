// /*
//  * @file TextureMip.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\Models\TextureMip.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Textures.Models;

internal readonly record struct TextureMip(
    uint Width,
    uint Height,
    uint Depth,
    uint Pitch,
    uint Rows,
    uint DepthPitch,
    ulong Offset = 0,
    bool InTail = false,
    uint TailOffset = 0,
    uint TailX = 0,
    uint TailY = 0);
