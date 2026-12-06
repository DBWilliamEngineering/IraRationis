// /*
//  * @file NetworkTraceCommand.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Diagnostics\Network\NetworkTraceCommand.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Diagnostics;
using System.Globalization;

namespace IraRationis.Cli.Diagnostics.Network;

internal static class NetworkTraceCommand
{
    internal static int Execute(
        string[] args,
        TextWriter report)
    {
        if (args.Length is < 2 or > 3
            || !int.TryParse(
                s: args[0],
                style: NumberStyles.None,
                provider: CultureInfo.InvariantCulture,
                result: out var processId)
            || processId <= 0)
        {
            throw new ArgumentException(message: "Usage: irx network-trace <pid> <output.etl> [seconds:1..300]");
        }

        var seconds = 60;

        if (args.Length == 3
            && (!int.TryParse(
                    s: args[2],
                    style: NumberStyles.None,
                    provider: CultureInfo.InvariantCulture,
                    result: out seconds)
                || seconds is < 1 or > 300))
        {
            throw new ArgumentException(message: "Network trace duration must be between 1 and 300 seconds.");
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(message: "Network tracing requires Windows.");
        }

        var tracePath = Path.GetFullPath(path: args[1]);
        var metadataPath = tracePath + ".txt";

        if (!Path
                .GetExtension(path: tracePath)
                .Equals(
                    value: ".etl",
                    comparisonType: StringComparison.OrdinalIgnoreCase)
            || File.Exists(path: tracePath)
            || File.Exists(path: metadataPath))
        {
            throw new ArgumentException(
                message: "Choose a new .etl output path; existing recordings are never overwritten.");
        }

        using var process = Process.GetProcessById(processId: processId);

        // Retain the original process handle so exit detection cannot follow PID reuse.
        _ = process.Handle;

        if (process.HasExited)
        {
            throw new InvalidOperationException(message: "The requested process has already exited.");
        }

        Directory.CreateDirectory(path: Path.GetDirectoryName(path: tracePath)!);

        using var metadata = new StreamWriter(
            stream: new FileStream(
                path: metadataPath,
                mode: FileMode.CreateNew,
                access: FileAccess.Write,
                share: FileShare.Read));

        using var cancelled = new ManualResetEventSlim();
        using var session = new NetworkTraceSession(path: tracePath);

        metadata.AutoFlush = true;

        metadata.WriteLine(
            value:
            $"processId={processId}; processName={process.ProcessName}; processStartUtc={process.StartTime.ToUniversalTime():O}");

        metadata.WriteLine(value: $"session={session.Name}; circularFileMiB=64; requestedSeconds={seconds}");

        metadata.WriteLine(
            value:
            "scope=user-mode provider PID; DNS events=3006,3008; Winsock-NameResolution events=1000..1014; Winsock-Sockets events=1..6,9..12,15,16; packetCapture=False");

        metadata.WriteLine(
            value:
            "Limits: service/worker-process events can be excluded; pre-capture requests are absent; circular capture can overwrite old events; no HTTP/authentication result is inferred from socket success.");

        report.WriteLine(value: $"[network] Starting session {session.Name} for {process.ProcessName} ({processId}).");
        session.EnableNetworkEvents(processId: (uint)processId);

        var started = Stopwatch.GetTimestamp();
        var duration = TimeSpan.FromSeconds(seconds: seconds);

        metadata.WriteLine(value: $"captureStartUtc={DateTime.UtcNow:O}");

        report.WriteLine(
            value:
            $"[network] Capturing DNS and socket lifecycle metadata for up to {seconds} seconds. Reproduce the Y/account-picker action now. Ctrl+C stops this capture.");

        report.WriteLine(
            value:
            "[network] This observes connection activity, not application login success. Provider scope can exclude asynchronous worker/service completions.");

        void Cancel(
            object? sender,
            ConsoleCancelEventArgs eventArgs)
        {
            eventArgs.Cancel = true;
            cancelled.Set();
        }

        Console.CancelKeyPress += Cancel;

        try
        {
            while (!process.HasExited
                   && Stopwatch.GetElapsedTime(startingTimestamp: started) < duration
                   && !cancelled.Wait(millisecondsTimeout: 100))
            {
            }
        }
        finally
        {
            Console.CancelKeyPress -= Cancel;
        }

        var statistics = session.Stop();

        metadata.WriteLine(
            value:
            $"captureEndUtc={DateTime.UtcNow:O}; eventsLost={statistics.EventsLost}; buffersLost={statistics.BuffersLost}; buffersWritten={statistics.BuffersWritten}");

        report.WriteLine(
            value:
            $"[network] Saved {tracePath}; eventsLost={statistics.EventsLost}; buffersLost={statistics.BuffersLost}.");

        report.WriteLine(value: $"[network] Capture scope and timestamps: {metadataPath}");

        return statistics.EventsLost == 0 && statistics.BuffersLost == 0
            ? 0
            : 3;
    }
}
