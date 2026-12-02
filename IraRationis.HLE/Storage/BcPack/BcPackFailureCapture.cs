// SPDX-License-Identifier: GPL-3.0-or-later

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
    private static readonly string? BaseDirectory = Environment.GetEnvironmentVariable("IRX_BCPACK_CAPTURE_DIR");
    private static readonly Dictionary<(ulong Mode, string Stage), int> Counts = new();
    private static readonly HashSet<(ulong Mode, string Stage, string Hash, uint Destination, uint Intermediate)>
        Seen = new();
    private static string? _directory;
    private static bool _stopped;
    private static long _bytes;

    private static ulong Mode(in StorageRequest request)
    {
        return (request.Options & 0x1EUL) >> 1;
    }

    internal static bool ShouldCapture(in StorageRequest request, string stage)
    {
        if (string.IsNullOrWhiteSpace(BaseDirectory))
        {
            return false;
        }

        lock (Gate)
        {
            return !_stopped && Seen.Count < MaxTotalSamples && _bytes < MaxTotalBytes &&
                   Counts.GetValueOrDefault((Mode(request), stage)) < MaxSamplesPerMode;
        }
    }

    internal static void Record(in StorageRequest request, string stage, string detail, ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty || payload.Length > MaxSampleBytes || !ShouldCapture(request, stage))
        {
            return;
        }

        lock (Gate)
        {
            var mode = Mode(request);
            var group = (mode, stage);

            if (_stopped || Seen.Count >= MaxTotalSamples || payload.Length > MaxTotalBytes - _bytes ||
                Counts.GetValueOrDefault(group) >= MaxSamplesPerMode)
            {
                return;
            }

            try
            {
                var hash = Convert.ToHexString(SHA256.HashData(payload));
                var key = (mode, stage, hash, request.DestinationSize, request.IntermediateSize);

                if (Seen.Contains(key))
                {
                    return;
                }

                _directory ??= Path.Combine(BaseDirectory!, $"run-{Environment.ProcessId}-{Guid.NewGuid():N}");
                Directory.CreateDirectory(_directory);
                var name = $"mode-{mode}-{stage}-{Seen.Count:D2}-{hash}.bin";

                using (var stream =
                       new FileStream(Path.Combine(_directory, name), FileMode.CreateNew, FileAccess.Write))
                {
                    stream.Write(payload);
                }

                // Account for the binary even if manifest publication fails.
                _bytes += payload.Length;
                Seen.Add(key);
                Counts[group] = Counts.GetValueOrDefault(group) + 1;
                var manifest = Path.Combine(_directory, "manifest.tsv");

                if (!File.Exists(manifest))
                {
                    File.AppendAllText(manifest,
                        "file\tmode\tstage\tdetail\toptions\tsourceBytes\tdestinationBytes\tintermediateBytes\tpayloadBytes\tsha256\n");
                }

                File.AppendAllText(manifest, string.Create(CultureInfo.InvariantCulture,
                    $"{name}\t{mode}\t{stage}\t{detail}\t0x{request.Options:X}\t{request.SourceSize}\t{request.DestinationSize}\t{request.IntermediateSize}\t{payload.Length}\t{hash}\n"));
                Console.Error.WriteLine(
                    $"[dstorage] R24 BCPack evidence: mode={mode}; stage={stage}; detail={detail}; bytes={payload.Length}; sha256={hash}.");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                                  ArgumentException or NotSupportedException or OutOfMemoryException)
            {
                _stopped = true;
                Console.Error.WriteLine($"[dstorage] R24 BCPack capture stopped: {exception.GetType().Name}.");
            }
        }
    }
}
