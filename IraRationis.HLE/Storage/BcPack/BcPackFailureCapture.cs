// /*
//  * @file BcPackFailureCapture.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Storage\BcPack\BcPackFailureCapture.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Globalization;
using System.Security.Cryptography;
using IraRationis.HLE.Storage.Models;

namespace IraRationis.HLE.Storage.BcPack;

// Local evidence only. No decoder result or destination publication is changed.
internal static class BcPackFailureCapture
{
    internal const uint MaxSampleBytes = 1024 * 1024;

    private const int MaxSamplesPerMode = 8;

    private const int MaxTotalSamples = 32;

    private const long MaxTotalBytes = 32L * 1024 * 1024;

    private static readonly object Gate = new();

    private static readonly string? BaseDirectory
        = Environment.GetEnvironmentVariable(variable: "IRX_BCPACK_CAPTURE_DIR");

    private static readonly Dictionary<(ulong Mode, string Stage), int> Counts = new();

    private static readonly HashSet<(ulong Mode, string Stage, string Hash, uint Destination, uint Intermediate)>
        Seen = new();

    private static string? _directory;

    private static bool _stopped;

    private static long _bytes;

    private static ulong Mode(
        in StorageRequest request)
    {
        return (request.Options & 0x1EUL) >> 1;
    }

    internal static bool ShouldCapture(
        in StorageRequest request,
        string stage)
    {
        if (string.IsNullOrWhiteSpace(value: BaseDirectory))
        {
            return false;
        }

        lock (Gate)
        {
            return !_stopped
                && Seen.Count < MaxTotalSamples
                && _bytes < MaxTotalBytes
                && Counts.GetValueOrDefault(key: (Mode(request: request), stage)) < MaxSamplesPerMode;
        }
    }

    internal static void Record(
        in StorageRequest request,
        string stage,
        string detail,
        ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty
            || payload.Length > MaxSampleBytes
            || !ShouldCapture(
                request: request,
                stage: stage))
        {
            return;
        }

        lock (Gate)
        {
            var mode = Mode(request: request);
            var group = (mode, stage);

            if (_stopped
                || Seen.Count >= MaxTotalSamples
                || payload.Length > MaxTotalBytes - _bytes
                || Counts.GetValueOrDefault(key: group) >= MaxSamplesPerMode)
            {
                return;
            }

            try
            {
                var hash = Convert.ToHexString(inArray: SHA256.HashData(source: payload));
                var key = (mode, stage, hash, request.DestinationSize, request.IntermediateSize);

                if (Seen.Contains(item: key))
                {
                    return;
                }

                _directory ??= Path.Combine(
                    path1: BaseDirectory!,
                    path2: $"run-{Environment.ProcessId}-{Guid.NewGuid():N}");

                Directory.CreateDirectory(path: _directory);
                var name = $"mode-{mode}-{stage}-{Seen.Count:D2}-{hash}.bin";

                using (var stream =
                       new FileStream(
                           path: Path.Combine(
                               path1: _directory,
                               path2: name),
                           mode: FileMode.CreateNew,
                           access: FileAccess.Write))
                {
                    stream.Write(buffer: payload);
                }

                // Account for the binary even if manifest publication fails.
                _bytes += payload.Length;
                Seen.Add(item: key);
                Counts[key: group] = Counts.GetValueOrDefault(key: group) + 1;

                var manifest = Path.Combine(
                    path1: _directory,
                    path2: "manifest.tsv");

                if (!File.Exists(path: manifest))
                {
                    File.AppendAllText(
                        path: manifest,
                        contents:
                        "file\tmode\tstage\tdetail\toptions\tsourceBytes\tdestinationBytes\tintermediateBytes\tpayloadBytes\tsha256\n");
                }

                File.AppendAllText(
                    path: manifest,
                    contents: string.Create(
                        provider: CultureInfo.InvariantCulture,
                        handler:
                        $"{name}\t{mode}\t{stage}\t{detail}\t0x{request.Options:X}\t{request.SourceSize}\t{request.DestinationSize}\t{request.IntermediateSize}\t{payload.Length}\t{hash}\n"));

                Console.Error.WriteLine(
                    value:
                    $"[dstorage] R24 BCPack evidence: mode={mode}; stage={stage}; detail={detail}; bytes={payload.Length}; sha256={hash}.");
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or ArgumentException
                                                  or NotSupportedException
                                                  or OutOfMemoryException)
            {
                _stopped = true;
                Console.Error.WriteLine(value: $"[dstorage] R24 BCPack capture stopped: {exception.GetType().Name}.");
            }
        }
    }
}
