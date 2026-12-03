// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Concurrent;
using System.Security.Cryptography;
using IraRationis.Game.Archives;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Diagnostics;
using GraphicsDevice = IraRationis.Graphics.ConsoleGraphicsDevice.ConsoleGraphicsDevice;

namespace IraRationis.Cli.Commands;

internal static class ShaderPrecompileCommand
{
    private const int MaximumFiles = 100000;
    private const int MaximumArchiveBytes = 512 * 1024 * 1024;
    private const long MaximumDecodedBytes = 8L << 30;
    private const int MaximumRecords = 65536;

    private static int Priority(string identity)
    {
        return NativeBlockProgramCompiler.IsSupportedContainer(identity)
               || identity == Bc7BlockEncoderCompiler.ContainerHash ||
               identity == CapturedBlockEncoderCompiler.ContainerHash ||
               RegionSampleCompiler.IsSupportedContainer(identity)
            ? 0
            : 1;
    }

    internal static int Execute(string[] args, TextWriter output)
    {
        if (args.Length != 3)
        {
            output.WriteLine("Usage: irx shader-precompile <archive-or-directory> <cache-root> <report.tsv>");

            return 2;
        }

        var input = Path.GetFullPath(args[0]);
        var cache = Path.GetFullPath(args[1]);
        var reportPath = Path.GetFullPath(args[2]);

        if (string.Equals(input, reportPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Corpus input and report must be distinct.");
        }

        Environment.SetEnvironmentVariable("IRX_HOST_SHADER_DISK_CACHE", "1");
        Environment.SetEnvironmentVariable("IRX_SHADER_WORK_CACHE_ROOT", cache);
        Environment.SetEnvironmentVariable("IRX_HOST_SHADER_CACHE_DIR", Path.Combine(cache, "host-shaders-v1"));
        Directory.CreateDirectory(cache);
        Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
        var report = TextWriter.Synchronized(output);
        using var manifest = new StreamWriter(reportPath, false);
        manifest.WriteLine("containerSha256\tstatus\tsource");
        var gate = new Lock();
        var seen = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var prepared = 0;
        var refused = 0;
        var duplicates = 0;
        var failures = 0;
        var processed = 0;
        var unique = 0;
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += handler;
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = GraphicsDevice.ShaderCompilerWorkers,
            CancellationToken = cancellation.Token
        };
        report.WriteLine(
            $"[shader-precompile] workers={options.MaxDegreeOfParallelism}; bytecode readiness only, not guest equivalence or PSO validation.");

        void Record(string identity, string status, string source)
        {
            var complete = Interlocked.Increment(ref processed);

            if ((complete & 127) == 0 || status == "bytecode-ready")
            {
                ShaderWork.BatchProgress("Corpus", complete, 0, Volatile.Read(ref prepared));
            }

            lock (gate)
            {
                manifest.WriteLine(
                    $"{identity}\t{status}\t{source.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ')}");

                // Only new unique containers are recorded; periodic flush avoids per-item fsync.
                if ((complete & 255) == 0 || status == "bytecode-ready")
                {
                    manifest.Flush();
                }
            }
        }

        void Process(string source, byte[]? bytes)
        {
            options.CancellationToken.ThrowIfCancellationRequested();

            if (bytes is null || !bytes.AsSpan().StartsWith("DXBC"u8))
            {
                Interlocked.Increment(ref failures);
                Record("-", "unrecognized-or-unpack-failed", source);

                return;
            }

            var identity = Convert.ToHexString(SHA256.HashData(bytes));

            if (!seen.TryAdd(identity, 0))
            {
                Interlocked.Increment(ref duplicates);

                return;
            }

            if (Interlocked.Increment(ref unique) > MaximumFiles)
            {
                throw new InvalidDataException("Corpus container count exceeds budget.");
            }

            try
            {
                var status = GraphicsDevice.PrepareCorpusShader(identity, bytes, report);

                if (status == "bytecode-ready")
                {
                    Interlocked.Increment(ref prepared);
                }
                else if (status == "no-admitted-stage-translator")
                {
                    Interlocked.Increment(ref refused);
                }
                else
                {
                    Interlocked.Increment(ref failures);
                }

                Record(identity, status, source);
            }
            catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or IOException
                                                  or ArgumentException or OverflowException)
            {
                Interlocked.Increment(ref failures);
                Record(identity, "failed", source);
                report.WriteLine($"[shader-precompile] {identity}: {exception.Message}");
            }
        }

        void ProcessFile(string file)
        {
            if (new FileInfo(file).Length > MaximumArchiveBytes)
            {
                throw new InvalidDataException($"Input exceeds archive budget: {file}");
            }

            var data = File.ReadAllBytes(file);

            if (data.AsSpan().StartsWith("DXBC"u8))
            {
                Process(file, data);

                return;
            }

            var records = new List<Sgd5Record>();
            long unpacked = 0;

            foreach (var record in Sgd5.Records(data))
            {
                options.CancellationToken.ThrowIfCancellationRequested();
                unpacked += record.UnpackedSize;

                if (records.Count == MaximumRecords || unpacked > MaximumDecodedBytes)
                {
                    throw new InvalidDataException("Shader archive record/decompression budget exceeded.");
                }

                records.Add(record);
            }

            if (records.Count == 0)
            {
                Interlocked.Increment(ref failures);
                Record("-", "no-sgd5-records", file);
            }

            Parallel.ForEach(records, options, record => Process(file, record.Unpack()));
        }

        try
        {
            if (File.Exists(input))
            {
                ProcessFile(input);
            }
            else
            {
                var files = Directory.EnumerateFiles(input, "*", new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        AttributesToSkip = FileAttributes.ReparsePoint,
                        IgnoreInaccessible = false
                    }).Where(static file =>
                        Path.GetExtension(file).ToLowerInvariant() is ".cdxil" or ".dxbc" or ".dxil" or ".sgd"
                            or ".sgd5")
                    .Take(MaximumFiles + 1).Order(StringComparer.Ordinal).ToArray();

                if (files.Length == 0 || files.Length > MaximumFiles)
                {
                    throw new InvalidDataException("Invalid corpus file count.");
                }

                // Archive processing owns its own parallelism; do not nest worker pools.
                var direct = files.Where(static file =>
                    Path.GetExtension(file).ToLowerInvariant() is ".cdxil" or ".dxbc" or ".dxil");
                // Names are scheduling hints only; content digests always determine identity.
                var prioritized = direct.OrderBy(static file => Priority(Path.GetFileNameWithoutExtension(file)))
                    .ThenBy(static file => file, StringComparer.Ordinal);
                Parallel.ForEach(prioritized, options, file =>
                {
                    if (new FileInfo(file).Length > 16 * 1024 * 1024)
                    {
                        throw new InvalidDataException($"Container exceeds size budget: {file}");
                    }

                    Process(file, File.ReadAllBytes(file));
                });

                foreach (var file in files.Where(static file =>
                             Path.GetExtension(file).ToLowerInvariant() is ".sgd" or ".sgd5"))
                {
                    ProcessFile(file);
                }
            }

            ShaderWork.BatchProgress("Corpus complete", processed, processed, prepared);
            report.WriteLine(
                $"[shader-precompile] unique={unique}; duplicate={duplicates}; bytecode-ready={prepared}; no-admitted-translator={refused}; failed={failures}; GPU-executed=not-measured");

            return failures == 0 && prepared > 0 ? 0 : 1;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            report.WriteLine("Cancelled: persisted artifacts remain available for resume.");

            return 130;
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    }
}
