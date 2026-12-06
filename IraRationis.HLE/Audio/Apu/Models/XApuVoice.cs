// /*
//  * @file XApuVoice.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Apu\Models\XApuVoice.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using Concentus.Structs;

namespace IraRationis.HLE.Audio.Apu.Models;

internal sealed class XApuVoice(
    OpusDecoder? decoder,
    int channels,
    XApuRateConverter? converter = null)
{
    public readonly int Channels = channels;

    public readonly XApuRateConverter? Converter = converter;

    public readonly OpusDecoder? Decoder = decoder;
}
