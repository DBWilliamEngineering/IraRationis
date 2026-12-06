// /*
//  * @file MediaInspection.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Decoding\Models\MediaInspection.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Media.Decoding.Models;

public sealed record MediaInspection(
    int Frames,
    int DistinctFrames,
    int AudioSamples,
    int Peak,
    int SampleRate,
    int Channels,
    string OutputDirectory);
