// /*
//  * @file CommandExecution.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Apu\XApuModule\CommandExecution.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.HLE.Audio.Apu.Models;

namespace IraRationis.HLE.Audio.Apu.XApuModule;

public static partial class XApuModule
{
    private static XApuResult ExecuteAudioCommand(
        XApuConnection connection,
        in XApuPendingCommand command)
    {
        var id = command.Id;
        var index = (int)id.Stream;
        var result = new XApuResult { Id = id, Pitch = 1, State = 0, StateData = 0, Microseconds = 0 };
        var voice = connection.Voices[index];

        switch (id.Kind)
        {
            case Activate:

                result.Error = ActivateVoice(
                    connection: connection,
                    index: index,
                    command: command.Activation);

                break;

            case Deactivate:

                voice?.Decoder?.Dispose();
                connection.Voices[index] = null;

                break;

            case Reset:

                voice?.Decoder?.ResetState();

                if ((id.Options & 4U) == 0)
                {
                    voice?.Converter?.Reset();
                }

                break;

            case Notify:

                break;

            case Process:

                if (voice == null)
                {
                    result.Error = InvalidStream;
                }
                else if (voice.Converter is not null)
                {
                    ConvertAudio(
                        connection: connection,
                        voice: voice,
                        command: command.Process,
                        result: ref result);
                }
                else
                {
                    Decode(
                        connection: connection,
                        voice: voice,
                        command: command.Process,
                        result: ref result);
                }

                break;

            default:

                result.Error = InvalidCommand;

                break;
        }

        return result;
    }

    // Caller owns the admission/result gate. The result and its decoded PCM
    // become visible before the real completion notification is raised.
    private static void PublishAudioResult(
        XApuConnection connection,
        in XApuResult result)
    {
        if (connection.Count >= connection.Results.Length)
        {
            Environment.FailFast(message: "[audio] XApu result queue invariant violated.");
        }

        var tail = connection.Head + connection.Count;

        if (tail >= connection.Results.Length)
        {
            tail -= connection.Results.Length;
        }

        connection.Results[tail] = result;
        connection.Count++;

        if ((result.Id.Options & SignalResult) != 0 && connection.Event != null)
        {
            try
            {
                _ = connection.Event.Set();
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or ObjectDisposedException)
            {
                // The completed result remains accessible through polling.
            }
        }
    }

    private static void RunAudioCommands(
        XApuConnection connection)
    {
        try
        {
            var commands = connection.Pending
                ?? throw new InvalidOperationException(message: "XApu worker queue unavailable.");

            var wake = connection.WorkReady
                ?? throw new InvalidOperationException(message: "XApu worker event unavailable.");

            for (;;)
            {
                var command = default(XApuPendingCommand);
                var available = false;

                lock (connection.Gate)
                {
                    if (connection.Closed)
                    {
                        return;
                    }

                    available = commands.TryDequeue(result: out command);
                }

                if (!available)
                {
                    _ = wake.WaitOne();

                    continue;
                }

                // Only this worker accesses the decoder and scratch storage.
                // Admission, result polling and notification are independent of codec work.
                var result = ExecuteAudioCommand(
                    connection: connection,
                    command: command);

                lock (connection.Gate)
                {
                    if (connection.Closed)
                    {
                        return;
                    }

                    PublishAudioResult(
                        connection: connection,
                        result: result);
                }
            }
        }
        catch (Exception exception)
        {
            Environment.FailFast(
                message: "[audio] XApu worker failed; no fabricated completion published.",
                exception: exception);
        }
    }
}
