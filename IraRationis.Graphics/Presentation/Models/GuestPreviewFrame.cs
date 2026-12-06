// /*
//  * @file GuestPreviewFrame.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Presentation\Models\GuestPreviewFrame.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Presentation.Models;

internal sealed record GuestPreviewFrame(
    long Id,
    int Width,
    int Height,
    byte[] Pixels,
    int NonBlack,
    bool Present);
