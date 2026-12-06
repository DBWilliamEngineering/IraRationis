// /*
//  * @file ColorStats.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Presentation\Models\ColorStats.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Presentation.Models;

internal readonly record struct ColorStats(
    int NonBlack,
    int NonZeroAlpha,
    byte MaxRgb,
    int Left,
    int Top,
    int Right,
    int Bottom,
    uint Center);
