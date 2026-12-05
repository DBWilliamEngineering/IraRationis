// SPDX-License-Identifier: GPL-3.0-or-later
// Explicit opt-in direct playback of a real XApu-decoded voice, not the guest mixer.

using IraRationis.Media.Audio;

namespace IraRationis.HLE.Audio.Apu;

internal static class RuntimePcmPlayback
{
    private static readonly string? Selection = Environment.GetEnvironmentVariable("IRX_RUNTIME_PCM_MONITOR_STREAM");
    private static readonly uint? SelectedStream = ParseSelection();
    private static readonly bool Enabled = OperatingSystem.IsWindows() &&
                                           (Selection == "auto" || SelectedStream.HasValue);
    private static readonly Lock Gate = new();
    private static XApuConnection? _connection;
    private static uint _stream;
    private static WindowsPcmMonitor? _monitor;
    private static bool _faulted;
    private static long _packets;

    private static uint? ParseSelection()
    {
        return uint.TryParse(Selection, out var stream) && stream < 500 ? stream : null;
    }

    internal static void Observe(XApuConnection connection, uint stream, ReadOnlySpan<short> samples, int channels)
    {
        if (!Enabled || samples.IsEmpty || (SelectedStream is { } selected && selected != stream))
        {
            return;
        }

        // Called under the connection gate. Never call into a connection from
        // this gate and never wait for audio device completion on a guest thread.
        lock (Gate)
        {
            if (_faulted || (_connection is not null && (!ReferenceEquals(_connection, connection) || _stream != stream)))
            {
                return;
            }

            try
            {
                if (_monitor is null)
                {
                    // Avoid permanently selecting a silent stream in automatic mode.
                    if (SelectedStream is null && !samples.ContainsAnyExcept((short)0))
                    {
                        return;
                    }

                    _monitor = new WindowsPcmMonitor();
                    _connection = connection;
                    _stream = stream;
                    _packets = 0;
                    Console.Error.WriteLine($"[audio] IRX-RUNTIME-PCM: selected decoded XApu stream={stream}; channels={channels}.");
                }

                if (_monitor.Faulted)
                {
                    _faulted = true;
                    _monitor.Dispose();
                    _monitor = null;
                    _connection = null;

                    return;
                }

                if (_monitor.TrySubmit(samples, channels))
                {
                    var count = ++_packets;

                    if (count <= 4 || (count & (count - 1)) == 0)
                    {
                        Console.Error.WriteLine($"[audio] IRX-RUNTIME-PCM: stream={stream}; queued={count}; played={_monitor.CompletedPackets}.");
                    }
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or IOException or
                                              UnauthorizedAccessException or PlatformNotSupportedException or OutOfMemoryException)
            {
                _faulted = true;
                _monitor?.Dispose();
                _monitor = null;
                _connection = null;
                Console.Error.WriteLine($"[audio] IRX-RUNTIME-PCM: host output unavailable: {exception.Message}.");
            }
        }
    }

    internal static void Detach(XApuConnection connection)
    {
        if (!Enabled)
        {
            return;
        }

        lock (Gate)
        {
            if (!ReferenceEquals(_connection, connection))
            {
                return;
            }

            // Dispose closes admission, and the existing device worker drains
            // accepted buffers without blocking the guest disconnect.
            _monitor?.Dispose();
            _monitor = null;
            _connection = null;
        }
    }
}
