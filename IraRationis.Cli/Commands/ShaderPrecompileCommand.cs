// /*
//  * @file ShaderPrecompileCommand.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Commands\ShaderPrecompileCommand.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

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

    private const int ProgressIntervalMask = 63;

    private const int ManifestFlushIntervalMask = 255;

    private const int MaximumCorpusWorkItems = 1000000;

    private static int Priority(
        string identity)
    {
        return NativeBlockProgramCompiler.IsSupportedContainer(hash: identity)
            || identity == Bc7BlockEncoderCompiler.ContainerHash
            || identity == CapturedBlockEncoderCompiler.ContainerHash
            || RegionSampleCompiler.IsSupportedContainer(identity: identity)
                ? 0
                : 1;
    }

    internal static int Execute(
        string[] args,
        TextWriter output)
    {
        if (args.Length != 3)
        {
            output.WriteLine(value: "Usage: irx shader-precompile <archive-or-directory> <cache-root> <report.tsv>");

            return 2;
        }

        var input = Path.GetFullPath(path: args[0]);
        var cache = Path.GetFullPath(path: args[1]);
        var reportPath = Path.GetFullPath(path: args[2]);

        if (string.Equals(
                a: input,
                b: reportPath,
                comparisonType: StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(message: "Corpus input and report must be distinct.");
        }

        Environment.SetEnvironmentVariable(
            variable: "IRX_HOST_SHADER_DISK_CACHE",
            value: "1");

        Environment.SetEnvironmentVariable(
            variable: "IRX_SHADER_WORK_CACHE_ROOT",
            value: cache);

        Environment.SetEnvironmentVariable(
            variable: "IRX_HOST_SHADER_CACHE_DIR",
            value: Path.Combine(
                path1: cache,
                path2: "host-shaders-v1"));

        Directory.CreateDirectory(path: cache);
        Directory.CreateDirectory(path: Path.GetDirectoryName(path: reportPath)!);
        var report = TextWriter.Synchronized(writer: output);

        using var manifest = new StreamWriter(
            path: reportPath,
            append: false);

        manifest.WriteLine(value: "containerSha256\tstatus\tsource");
        var gate = new Lock();
        var seen = new ConcurrentDictionary<string, byte>(comparer: StringComparer.Ordinal);
        var prepared = 0;
        var diagnosticPrepared = 0;
        var refused = 0;
        var duplicates = 0;
        var failures = 0;
        var processed = 0;
        var unique = 0;
        var total = 0;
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
            value:
            $"[shader-precompile] workers={options.MaxDegreeOfParallelism}; bytecode readiness only, not guest equivalence or PSO validation.");

        // Caller holds gate. Publish progress only after the corresponding row
        // has been written, and never publish an older count after a newer one.
        void AdvanceUnderGate()
        {
            var complete = ++processed;

            if ((complete & ManifestFlushIntervalMask) == 0 || complete == total)
            {
                manifest.Flush();
            }

            if ((complete & ProgressIntervalMask) == 0 || complete == total)
            {
                ShaderWork.BatchProgress(
                    batch: "Corpus",
                    done: complete,
                    total: total,
                    ready: Volatile.Read(location: ref prepared));

                report.WriteLine(
                    value:
                    $"[shader-precompile] {complete}/{total}; bytecode-ready={Volatile.Read(location: ref prepared)}; diagnostic-bytecode-ready={Volatile.Read(location: ref diagnosticPrepared)}; duplicates={Volatile.Read(location: ref duplicates)}; refused={Volatile.Read(location: ref refused)}; failed={Volatile.Read(location: ref failures)}");
            }
        }

        void Record(
            string identity,
            string status,
            string source)
        {
            lock (gate)
            {
                manifest.WriteLine(
                    value:
                    $"{identity}\t{status}\t{source.Replace(oldChar: '\t', newChar: ' ').Replace(oldChar: '\r', newChar: ' ').Replace(oldChar: '\n', newChar: ' ')}");

                AdvanceUnderGate();
            }
        }

        void Process(
            string source,
            byte[]? bytes)
        {
            options.CancellationToken.ThrowIfCancellationRequested();

            if (bytes is null
                || !bytes
                    .AsSpan()
                    .StartsWith(value: "DXBC"u8))
            {
                Interlocked.Increment(location: ref failures);

                Record(
                    identity: "-",
                    status: "unrecognized-or-unpack-failed",
                    source: source);

                return;
            }

            var identity = Convert.ToHexString(inArray: SHA256.HashData(source: bytes));

            if (!seen.TryAdd(
                    key: identity,
                    value: 0))
            {
                lock (gate)
                {
                    Interlocked.Increment(location: ref duplicates);
                    AdvanceUnderGate();
                }

                return;
            }

            if (Interlocked.Increment(location: ref unique) > MaximumFiles)
            {
                throw new InvalidDataException(message: "Corpus container count exceeds budget.");
            }

            try
            {
                var status = GraphicsDevice.PrepareCorpusShader(
                    identity: identity,
                    bytes: bytes,
                    report: report);

                if (status == "bytecode-ready")
                {
                    Interlocked.Increment(location: ref prepared);
                }
                else if (status == "diagnostic-bytecode-ready")
                {
                    Interlocked.Increment(location: ref diagnosticPrepared);
                }
                else if (status == "no-admitted-stage-translator")
                {
                    Interlocked.Increment(location: ref refused);
                }
                else
                {
                    Interlocked.Increment(location: ref failures);
                }

                Record(
                    identity: identity,
                    status: status,
                    source: source);
            }
            catch (Exception exception) when (exception is InvalidDataException
                                                  or NotSupportedException
                                                  or IOException
                                                  or ArgumentException
                                                  or OverflowException)
            {
                Interlocked.Increment(location: ref failures);

                Record(
                    identity: identity,
                    status: "failed",
                    source: source);

                report.WriteLine(value: $"[shader-precompile] {identity}: {exception.Message}");
            }
        }

        void ProcessFile(
            string file,
            bool beginCorpus = false)
        {
            if (new FileInfo(fileName: file).Length > MaximumArchiveBytes)
            {
                throw new InvalidDataException(message: $"Input exceeds archive budget: {file}");
            }

            var data = File.ReadAllBytes(path: file);

            if (data
                .AsSpan()
                .StartsWith(value: "DXBC"u8))
            {
                if (beginCorpus)
                {
                    BeginCorpus(count: 1);
                }

                Process(
                    source: file,
                    bytes: data);

                return;
            }

            var records = new List<Sgd5Record>();
            long unpacked = 0;

            foreach (var record in Sgd5.Records(file: data))
            {
                options.CancellationToken.ThrowIfCancellationRequested();
                unpacked = checked(unpacked + record.UnpackedSize);

                if (records.Count == MaximumRecords || unpacked > MaximumDecodedBytes)
                {
                    throw new InvalidDataException(message: "Shader archive record/decompression budget exceeded.");
                }

                records.Add(item: record);
            }

            if (beginCorpus)
            {
                // Reuse this immutable archive snapshot for the count and work;
                // avoid a second full read and structural scan on single-file input.
                BeginCorpus(
                    count: Math.Max(
                        val1: 1,
                        val2: records.Count));
            }

            if (records.Count == 0)
            {
                Interlocked.Increment(location: ref failures);

                Record(
                    identity: "-",
                    status: "no-sgd5-records",
                    source: file);
            }

            Parallel.ForEach(
                source: records,
                parallelOptions: options,
                body: record => Process(
                    source: file,
                    bytes: record.Unpack()));
        }

        // Count archive entries before compilation. The denominator is work items,
        // not unique shaders or pipeline objects. Discovery uses one archive at a time.
        int CountFile(
            string file)
        {
            options.CancellationToken.ThrowIfCancellationRequested();

            if (new FileInfo(fileName: file).Length > MaximumArchiveBytes)
            {
                throw new InvalidDataException(message: $"Input exceeds archive budget: {file}");
            }

            var data = File.ReadAllBytes(path: file);

            if (data
                .AsSpan()
                .StartsWith(value: "DXBC"u8))
            {
                return 1;
            }

            var count = 0;
            long unpacked = 0;

            foreach (var record in Sgd5.Records(file: data))
            {
                options.CancellationToken.ThrowIfCancellationRequested();
                unpacked = checked(unpacked + record.UnpackedSize);

                if (++count > MaximumRecords || unpacked > MaximumDecodedBytes)
                {
                    throw new InvalidDataException(message: "Archive discovery budget exceeded.");
                }
            }

            return Math.Max(
                val1: 1,
                val2: count);
        }

        void BeginCorpus(
            int count)
        {
            if (count <= 0 || count > MaximumCorpusWorkItems)
            {
                throw new InvalidDataException(message: "Corpus work-item budget exceeded.");
            }

            total = count;

            ShaderWork.BatchProgress(
                batch: "Corpus",
                done: 0,
                total: total,
                ready: 0);

            report.WriteLine(
                value:
                $"[shader-precompile] discovered-work-items={total}; unique identities determined during processing.");
        }

        try
        {
            report.WriteLine(value: "[shader-precompile] Discovering archive records before compilation.");

            if (File.Exists(path: input))
            {
                ProcessFile(
                    file: input,
                    beginCorpus: true);
            }
            else
            {
                var files = Directory
                    .EnumerateFiles(
                        path: input,
                        searchPattern: "*",
                        enumerationOptions: new EnumerationOptions
                        {
                            RecurseSubdirectories = true,
                            AttributesToSkip = FileAttributes.ReparsePoint,
                            IgnoreInaccessible = false
                        })
                    .Where(
                        predicate: static file =>
                            Path
                                    .GetExtension(path: file)
                                    .ToLowerInvariant() is ".cdxil"
                                or ".dxbc"
                                or ".dxil"
                                or ".sgd"
                                or ".sgd5")
                    .Take(count: MaximumFiles + 1)
                    .Order(comparer: StringComparer.Ordinal)
                    .ToArray();

                if (files.Length == 0 || files.Length > MaximumFiles)
                {
                    throw new InvalidDataException(message: "Invalid corpus file count.");
                }

                var archives = files
                    .Where(
                        predicate: file => Path
                            .GetExtension(path: file)
                            .ToLowerInvariant() is ".sgd" or ".sgd5")
                    .ToArray();

                var discovered = files.Length - archives.Length;

                foreach (var archive in archives)
                {
                    discovered = checked(discovered + CountFile(file: archive));

                    if (discovered > MaximumCorpusWorkItems)
                    {
                        throw new InvalidDataException(message: "Corpus work-item budget exceeded.");
                    }
                }

                BeginCorpus(count: discovered);

                // Archive processing owns its own parallelism; do not nest worker pools.
                var direct = files.Where(
                    predicate: static file =>
                        Path
                            .GetExtension(path: file)
                            .ToLowerInvariant() is ".cdxil" or ".dxbc" or ".dxil");

                // Observed complete definitions provide dependency fan-out hints.
                // Scheduling never establishes stage validity or native PSO readiness.
                var demand = CapturedPipelineDemand.Read(
                    inventory: input,
                    report: report,
                    cancellationToken: options.CancellationToken);

                var prioritized = direct
                    .OrderBy(
                        keySelector: static file => Priority(identity: Path.GetFileNameWithoutExtension(path: file)))
                    .ThenByDescending(
                        keySelector: file => demand.GetPriority(identity: Path.GetFileNameWithoutExtension(path: file)))
                    .ThenBy(
                        keySelector: static file => file,
                        comparer: StringComparer.Ordinal);

                Parallel.ForEach(
                    source: prioritized,
                    parallelOptions: options,
                    body: file =>
                    {
                        if (new FileInfo(fileName: file).Length > 16 * 1024 * 1024)
                        {
                            throw new InvalidDataException(message: $"Container exceeds size budget: {file}");
                        }

                        Process(
                            source: file,
                            bytes: File.ReadAllBytes(path: file));
                    });

                foreach (var file in archives)
                {
                    ProcessFile(file: file);
                }
            }

            if (processed != total)
            {
                throw new InvalidDataException(
                    message: $"Corpus changed during preparation: expected {total}, processed {processed}.");
            }

            ShaderWork.BatchProgress(
                batch: "Corpus complete",
                done: processed,
                total: total,
                ready: prepared);

            manifest.Flush();

            report.WriteLine(
                value:
                $"[shader-precompile] unique={unique}; duplicate={duplicates}; bytecode-ready={prepared}; diagnostic-bytecode-ready={diagnosticPrepared}; no-admitted-translator={refused}; failed={failures}; GPU-executed=not-measured");

            return failures == 0
                && refused == 0
                && prepared > 0
                && prepared == unique
                && processed == total
                && unique + duplicates == total
                    ? 0
                    : 1;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            report.WriteLine(value: "Cancelled: persisted artifacts remain available for resume.");

            return 130;
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    }
}
