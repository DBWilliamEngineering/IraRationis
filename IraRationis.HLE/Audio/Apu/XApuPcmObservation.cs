// /*
//  * @file XApuPcmObservation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Apu\XApuPcmObservation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Media.Audio;
using XApu = IraRationis.HLE.Audio.Apu.XApuModule.XApuModule;

namespace IraRationis.HLE.Audio.Apu;

internal sealed class XApuPcmObservation(
    uint stream,
    IPcmPacketSink sink) : IDisposable
{
    private readonly Lock _gate = new();

    private bool _closed;

    private XApuConnection? _selected;

    public void Dispose()
    {
        lock (_gate)
        {
            _closed = true;

            _selected = null;
        }

        _ = Interlocked.CompareExchange(
            location1: ref XApu.PcmObservation,
            value: null,
            comparand: this);
    }

    internal void Observe(
        XApuConnection connection,
        uint index,
        ReadOnlySpan<short> samples,
        int channels)
    {
        if (index != stream)
        {
            return;
        }

        lock (_gate)
        {
            if (_closed)
            {
                return;
            }

            _selected ??= connection;

            if (!ReferenceEquals(
                    objA: _selected,
                    objB: connection))
            {
                return;
            }

            try
            {
                _ = sink.TrySubmit(
                    samples: samples,
                    channels: channels);
            }
            catch (Exception)
            {
                // A failing diagnostic sink cannot change the guest ABI contract.
                _closed = true;

                _selected = null;
            }
        }
    }
}
