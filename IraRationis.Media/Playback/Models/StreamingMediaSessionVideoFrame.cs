// /*
//  * @file StreamingMediaSessionVideoFrame.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Playback\Models\StreamingMediaSessionVideoFrame.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Media.Playback.Models;

internal readonly record struct StreamingMediaSessionVideoFrame(
    int Index,
    byte[] Buffer);
