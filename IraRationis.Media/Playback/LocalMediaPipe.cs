// /*
//  * @file LocalMediaPipe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Playback\LocalMediaPipe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Diagnostics;

namespace IraRationis.Media.Playback;

/// <summary>Owns an explicitly selected local decoder process and its binary output pipe.</summary>
internal static class LocalMediaPipe
{
    internal static async Task ReadAsync(
        string ffmpeg,
        string input,
        string[] arguments,
        Func<Stream, CancellationToken, Task> consume,
        CancellationToken cancellationToken)
    {
        var executable = Path.GetFullPath(path: ffmpeg);
        var path = Path.GetFullPath(path: input);

        if (!File.Exists(path: executable) || !File.Exists(path: path))
        {
            throw new FileNotFoundException(message: "FFmpeg executable or local media file not found.");
        }

        var start = new ProcessStartInfo(fileName: executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (var argument in new[]
                 {
                     "-hide_banner", "-nostdin", "-loglevel", "error",
                     "-protocol_whitelist", "file,pipe", "-i", path
                 })
        {
            start.ArgumentList.Add(item: argument);
        }

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(item: argument);
        }

        start.ArgumentList.Add(item: "pipe:1");

        using var process = Process.Start(startInfo: start)
            ?? throw new InvalidOperationException(message: "Decoder did not start.");

        var errors = process.StandardError.ReadToEndAsync();

        try
        {
            await consume(
                    arg1: process.StandardOutput.BaseStream,
                    arg2: cancellationToken)
                .ConfigureAwait(continueOnCapturedContext: false);

            await process
                .WaitForExitAsync(cancellationToken: cancellationToken)
                .ConfigureAwait(continueOnCapturedContext: false);

            var message = await errors.ConfigureAwait(continueOnCapturedContext: false);

            if (process.ExitCode != 0)
            {
                throw new InvalidDataException(message: $"FFmpeg exit {process.ExitCode}: {message}");
            }
        }
        finally
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                    // The child exited between the state check and termination.
                }
            }

            await process
                .WaitForExitAsync()
                .ConfigureAwait(continueOnCapturedContext: false);

            _ = await errors.ConfigureAwait(continueOnCapturedContext: false);
        }
    }

    internal static async Task<int> FillAsync(
        Stream stream,
        Memory<byte> destination,
        CancellationToken cancellationToken)
    {
        var count = 0;

        while (count < destination.Length)
        {
            var read = await stream
                .ReadAsync(
                    buffer: destination[count..],
                    cancellationToken: cancellationToken)
                .ConfigureAwait(continueOnCapturedContext: false);

            if (read == 0)
            {
                break;
            }

            count += read;
        }

        return count;
    }
}
