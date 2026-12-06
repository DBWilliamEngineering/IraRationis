// /*
//  * @file RuntimePcmObservation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Diagnostics\RuntimePcmObservation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Globalization;
using IraRationis.HLE.Audio.Apu.XApuModule;
using IraRationis.Media.Audio;

namespace IraRationis.Cli.Diagnostics;

/// <summary>Owns the optional single-voice PCM diagnostic for one runtime launch.</summary>
internal sealed class RuntimePcmObservation : IDisposable
{
    private readonly WindowsPcmMonitor _monitor;

    private readonly CountingPcmSink _sink;

    private IDisposable? _registration;

    private RuntimePcmObservation(
        WindowsPcmMonitor monitor,
        CountingPcmSink sink,
        IDisposable registration)
    {
        _monitor = monitor;

        _sink = sink;

        _registration = registration;
    }

    public void Dispose()
    {
        var registration = Interlocked.Exchange(
            location1: ref _registration,
            value: null);

        if (registration is null)
        {
            return;
        }

        // Stop observing before closing the sink. The registration waits for any
        // in-flight diagnostic callback, and does not acquire a connection lock.
        registration.Dispose();

        _monitor.Dispose();

        var drained = _monitor.WaitForCompletion(timeout: TimeSpan.FromSeconds(seconds: 8));

        Console.Error.WriteLine(
            value: $"[audio] IRX-R41: observed={_sink.Observed}; frames={_sink.Frames}; "
            + $"accepted={_sink.Accepted}; completed={_monitor.CompletedPackets}; "
            + $"drained={drained}; faulted={_monitor.Faulted}.");
    }

    internal static RuntimePcmObservation? Start()
    {
        var value = Environment.GetEnvironmentVariable(variable: "IRX_RUNTIME_PCM_STREAM");

        if (string.IsNullOrWhiteSpace(value: value))
        {
            return null;
        }

        if (!uint.TryParse(
                s: value,
                style: NumberStyles.None,
                provider: CultureInfo.InvariantCulture,
                result: out var stream)
            || stream >= 500)
        {
            throw new ArgumentException(message: "IRX_RUNTIME_PCM_STREAM must be a voice index from 0 to 499.");
        }

        Console.Error.WriteLine(
            value: $"[audio] IRX-R41: diagnostic PCM observer enabled for stream={stream}; single voice, not a mixer.");

        var monitor = new WindowsPcmMonitor();
        var sink = new CountingPcmSink(monitor: monitor);

        try
        {
            var registration = XApuModule.BeginPcmObservation(
                stream: stream,
                sink: sink);

            return new RuntimePcmObservation(
                monitor: monitor,
                sink: sink,
                registration: registration);
        }
        catch
        {
            monitor.Dispose();

            _ = monitor.WaitForCompletion(timeout: TimeSpan.FromSeconds(seconds: 8));

            throw;
        }
    }
}
