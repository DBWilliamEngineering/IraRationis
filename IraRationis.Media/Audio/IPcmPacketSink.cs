// /*
//  * @file IPcmPacketSink.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Audio\IPcmPacketSink.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Media.Audio;

/// <summary>
///     Receives interleaved 48 kHz PCM16. The span is valid only during the call.
///     Implementations must copy retained data and must not block the producer.
/// </summary>
public interface IPcmPacketSink
{
    bool TrySubmit(
        ReadOnlySpan<short> samples,
        int channels);
}
