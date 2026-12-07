// SPDX-License-Identifier: GPL-3.0-or-later
using System.Security.Cryptography;
using IraRationis.Graphics.Shaders.Models;

namespace IraRationis.Cli.Commands;

/// <summary>Builds a verified, pointer-free replay corpus from explicitly selected local captures.</summary>
internal static class PipelineCorpusMergeCommand
{
    private const int MaximumSources = 256;
    private const int MaximumBlobCount = 262144;
    private const int MaximumContainerBytes = 16 * 1024 * 1024;
    private const int MaximumRootBytes = 64 * 1024 * 1024;
    private const long MaximumCorpusBytes = 16L * 1024 * 1024 * 1024;
    private const long MaximumObservations = 4L * 1024 * 1024;
    private const string ShaderExtension = ".cdxil";
    private const string RootExtension = ".root.bin";
    private const string PipelineExtension = ".irxguestpso";
    private const string PipelineDirectory = "guest-pipelines";

    private static readonly EnumerationOptions Flat = new()
    {
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false
    };

    private static readonly EnumerationOptions Sharded = new()
    {
        RecurseSubdirectories = true,
        MaxRecursionDepth = 1,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false
    };

    internal static int Execute(string[] args, TextWriter output)
    {
        if (args.Length < 2 || args.Length > MaximumSources + 1)
        {
            output.WriteLine("Usage: irx pipeline-corpus-merge <new-directory> <capture-directory> [...]");
            return 2;
        }

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += cancel;
        try
        {
            Merge(args[0], args[1..], output, cancellation.Token);
            return 0;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            output.WriteLine("[pipeline-corpus-merge] cancelled; no replay corpus published.");
            return 130;
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }

    private static void Merge(string destination, string[] sources, TextWriter output, CancellationToken cancellation)
    {
        destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        var parent = Path.GetDirectoryName(destination) ?? throw new InvalidDataException("Invalid replay destination.");
        if (File.Exists(destination) || Directory.Exists(destination))
        {
            throw new IOException("Replay destination must not already exist.");
        }

        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var resolved = new HashSet<string>(comparer);
        foreach (var source in sources)
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
            RequireDirectory(full);
            RequireDirectory(Path.Combine(full, PipelineDirectory));
            if (Within(destination, full) || Within(full, destination))
            {
                throw new InvalidDataException("Capture and replay destination must not overlap.");
            }
            resolved.Add(full);
        }

        Directory.CreateDirectory(parent);
        var staging = Path.Combine(parent, ".irx-replay-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var published = false;
        try
        {
            Directory.CreateDirectory(Path.Combine(staging, PipelineDirectory));
            var corpus = new Corpus(staging, output, cancellation);
            foreach (var source in resolved)
            {
                cancellation.ThrowIfCancellationRequested();
                corpus.Import(source);
            }
            corpus.VerifyDependencies();
            cancellation.ThrowIfCancellationRequested();
            Directory.Move(staging, destination);
            published = true;
            corpus.Report(resolved.Count);
        }
        finally
        {
            if (!published && Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
        }
    }

    private static bool Within(string path, string parent)
    {
        var relative = Path.GetRelativePath(parent, path);
        return !Path.IsPathRooted(relative)
            && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static void RequireDirectory(string path)
    {
        var info = new DirectoryInfo(path);
        if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException("Missing or redirected capture directory: " + path);
        }
    }

    private static string ParseIdentity(string path, string extension)
    {
        var name = Path.GetFileName(path);
        if (!name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Unexpected replay artifact extension: " + path);
        }
        var identity = name[..^extension.Length].ToUpperInvariant();
        if (identity.Length != 64 || !identity.All(static value => char.IsAsciiHexDigit(value)))
        {
            throw new InvalidDataException("Invalid content identity: " + path);
        }
        return identity;
    }

    private sealed class Corpus(string destination, TextWriter output, CancellationToken cancellation)
    {
        private readonly HashSet<string> _shaders = new(StringComparer.Ordinal);
        private readonly HashSet<string> _roots = new(StringComparer.Ordinal);
        private readonly HashSet<string> _pipelines = new(StringComparer.Ordinal);
        private readonly HashSet<string> _missingShaders = new(StringComparer.Ordinal);
        private readonly HashSet<string> _missingRoots = new(StringComparer.Ordinal);
        private long _bytes;
        private long _observations;
        private long _duplicates;
        private int _incomplete;
        private int _missingDependencies;

        internal void Import(string source)
        {
            foreach (var path in Directory.EnumerateFiles(source, "*", Flat))
            {
                cancellation.ThrowIfCancellationRequested();
                if (path.EndsWith(ShaderExtension, StringComparison.OrdinalIgnoreCase))
                {
                    ImportBlob(path, ShaderExtension, MaximumContainerBytes, _shaders);
                }
                else if (path.EndsWith(RootExtension, StringComparison.OrdinalIgnoreCase))
                {
                    ImportBlob(path, RootExtension, MaximumRootBytes, _roots);
                }
            }
            var directory = Path.Combine(source, PipelineDirectory);
            foreach (var path in Directory.EnumerateFiles(directory, "*" + PipelineExtension, Sharded))
            {
                ImportPipeline(path);
            }
        }

        private void CountObservation()
        {
            cancellation.ThrowIfCancellationRequested();
            if (++_observations > MaximumObservations)
            {
                throw new InvalidDataException("Replay observation budget exceeded.");
            }
            if ((_observations & 1023) == 0)
            {
                output.WriteLine($"[pipeline-corpus-merge] observations={_observations}; shaders={_shaders.Count}; pipelines={_pipelines.Count}; duplicates={_duplicates}");
            }
        }

        private void Reserve(long bytes)
        {
            if (bytes <= 0 || bytes > MaximumCorpusBytes - _bytes)
            {
                throw new InvalidDataException("Replay corpus byte budget exceeded.");
            }
            _bytes += bytes;
        }

        private void ImportBlob(string path, string extension, int maximum, HashSet<string> identities)
        {
            CountObservation();
            var identity = ParseIdentity(path, extension);
            using var input = OpenBounded(path, maximum);
            if (identities.Contains(identity))
            {
                VerifyHash(input, identity);
                _duplicates++;
                return;
            }
            if (_shaders.Count + _roots.Count >= MaximumBlobCount)
            {
                throw new InvalidDataException("Replay blob count exceeded.");
            }
            Reserve(input.Length);
            var target = Path.Combine(destination, identity + extension);
            CopyVerified(input, target, identity);
            identities.Add(identity);
        }

        private void ImportPipeline(string path)
        {
            CountObservation();
            var identity = ParseIdentity(path, PipelineExtension);
            using var input = OpenBounded(path, GuestPipelineDefinition.MaximumBytes);
            if (_pipelines.Contains(identity))
            {
                VerifyHash(input, identity);
                _duplicates++;
                return;
            }
            if (_pipelines.Count >= GuestPipelineDefinition.MaximumDefinitions)
            {
                throw new InvalidDataException("Replay guest definition count exceeded.");
            }
            Reserve(input.Length);
            var shard = Path.Combine(destination, PipelineDirectory, identity[..2]);
            Directory.CreateDirectory(shard);
            var target = Path.Combine(shard, identity + PipelineExtension);
            CopyVerified(input, target, identity);
            _pipelines.Add(identity);
        }

        internal void VerifyDependencies()
        {
            if (_pipelines.Count == 0)
            {
                throw new InvalidDataException("No verified guest pipeline definitions in selected captures.");
            }
            foreach (var identity in _pipelines)
            {
                cancellation.ThrowIfCancellationRequested();
                var path = Path.Combine(destination, PipelineDirectory, identity[..2], identity + PipelineExtension);
                var definition = GuestPipelineDefinition.Decode(GuestPipelineDefinition.ReadVerified(path));
                if (!definition.Complete)
                {
                    _incomplete++;
                }
                var missing = !_roots.Contains(definition.Root);
                if (missing)
                {
                    _missingRoots.Add(definition.Root);
                }
                foreach (var stage in definition.Stages)
                {
                    if (!_shaders.Contains(stage.Container))
                    {
                        _missingShaders.Add(stage.Container);
                        missing = true;
                    }
                }
                if (missing)
                {
                    _missingDependencies++;
                }
            }
        }

        internal void Report(int sources)
        {
            output.WriteLine($"[pipeline-corpus-merge] sources={sources}; observations={_observations}; unique-shader-containers={_shaders.Count}; root-signatures={_roots.Count}; guest-definitions={_pipelines.Count}; duplicate-artifacts={_duplicates}; incomplete-definitions={_incomplete}; missing-dependency-definitions={_missingDependencies}; missing-shader-identities={_missingShaders.Count}; missing-root-identities={_missingRoots.Count}; bytes={_bytes}; native-PSOs=not-measured; title-coverage=unknown");
        }

        private static FileStream OpenBounded(string path, int maximum)
        {
            var info = new FileInfo(path);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException("Missing or redirected artifact: " + path);
            }
            var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
            if (input.Length <= 0 || input.Length > maximum)
            {
                input.Dispose();
                throw new InvalidDataException("Artifact exceeds replay bounds: " + path);
            }
            return input;
        }

        private static void VerifyHash(Stream input, string identity)
        {
            if (Convert.ToHexString(SHA256.HashData(input)) != identity)
            {
                throw new InvalidDataException("Replay artifact hash mismatch: " + identity);
            }
        }

        private void CopyVerified(FileStream input, string target, string identity)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var outputStream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.SequentialScan);
            var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
            try
            {
                var remaining = input.Length;
                while (remaining > 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var count = input.Read(buffer, 0, (int)Math.Min(remaining, 65536));
                    if (count == 0)
                    {
                        throw new EndOfStreamException("Replay artifact truncated during import.");
                    }
                    hash.AppendData(buffer, 0, count);
                    outputStream.Write(buffer, 0, count);
                    remaining -= count;
                }
                if (input.ReadByte() != -1 || Convert.ToHexString(hash.GetHashAndReset()) != identity)
                {
                    throw new InvalidDataException("Replay artifact changed or failed content verification: " + identity);
                }
                outputStream.Flush();
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }
}
