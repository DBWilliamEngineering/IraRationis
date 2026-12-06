// /*
//  * @file StreamingPlaybackResult.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Playback\Models\StreamingPlaybackResult.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Media.Playback.Models;

public sealed record StreamingPlaybackResult(
    int DecodedFrames,
    int PresentedFrames,
    int SkippedFrames,
    bool Cancelled,
    double AudioSeconds);
