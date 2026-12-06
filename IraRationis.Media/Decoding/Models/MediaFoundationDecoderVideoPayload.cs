// /*
//  * @file MediaFoundationDecoderVideoPayload.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Decoding\Models\MediaFoundationDecoderVideoPayload.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Media.Decoding.Models;

internal sealed record MediaFoundationDecoderVideoPayload(
    int Width,
    int Height,
    int FrameBytes,
    long Start,
    byte[] Frames);
