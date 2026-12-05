/*
 * @file PipelineCorpusEvidence.cs
 * @description Joins launch capture inventories with pipeline configuration and runtime evidence.
 * @author Damon William
 * @date 2026-12-02
 */

using System.Security.Cryptography;

namespace IraRationis.Cli.Diagnostics;

internal static class PipelineCorpusEvidence
{
    private const string InventoryFolder = "pipeline-inventory";
    private const string InventoryManifest = "manifest-r24.tsv";
    private const int MaximumCaptureRecords = 32768;
    private const int MaximumEventRows = 8192;
    private const long MaximumManifestBytes = 16L << 20;
    private const long MaximumPipelineRecordBytes = 16L << 20;
    private const long MaximumTitleLogBytes = 256L << 20;
    private static readonly EnumerationOptions DirectFiles = new()
    {
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    internal static void WriteIfAvailable(string input, string output)
    {
        if (!Directory.Exists(input))
        {
            return;
        }

        var directory = Path.TrimEndingDirectorySeparator(input);
        var directInventory =
            string.Equals(Path.GetFileName(directory), InventoryFolder, StringComparison.OrdinalIgnoreCase);
        var inventory = directInventory ? directory : Path.Combine(directory, InventoryFolder);
        var manifest = Path.Combine(inventory, InventoryManifest);

        if (!File.Exists(manifest))
        {
            return;
        }

        var launch = directInventory
            ? Path.GetDirectoryName(directory)
              ?? directory
            : directory;

        WriteRootGroups(manifest, output);
        WritePipelineCombinations(Path.Combine(launch, "pipeline-cache"), output);
        WriteCaptureEvents(launch, output);
    }

    private static void WriteRootGroups(string manifest, string output)
    {
        var groups =
            new Dictionary<(string Stage, string Root, string Capability), int>();

        var rows = 0;

        foreach (var line in ReadBoundedLines(manifest, MaximumManifestBytes).Skip(1))
        {
            if (++rows > MaximumCaptureRecords)
            {
                throw new InvalidDataException("Pipeline inventory row budget exceeded.");
            }

            var fields = line.Split('\t');

            if (fields.Length != 6)
            {
                throw new InvalidDataException("Unexpected pipeline inventory column count.");
            }

            var key = (fields[0], fields[2], fields[5]);

            groups[key] = groups.GetValueOrDefault(key) + 1;
        }

        using var writer = new StreamWriter(Path.Combine(output, "root-requirements.tsv"), false);

        writer.WriteLine("stage\trootSha256\treportedCapability\tshaderEntries");

        foreach (var (key, count) in groups.OrderByDescending(static group => group.Value)
                     .ThenBy(static group => group.Key.Stage, StringComparer.Ordinal)
                     .ThenBy(static group => group.Key.Root, StringComparer.Ordinal)
                     .ThenBy(static group => group.Key.Capability, StringComparer.Ordinal))
        {
            writer.WriteLine($"{key.Stage}\t{key.Root}\t{key.Capability}\t{count}");
        }

        using var shared = new StreamWriter(Path.Combine(output, "root-coverage.tsv"), false);
        shared.WriteLine("rootSha256\tshaderEntries\tstages");

        var roots = groups.Where(static entry => entry.Key.Root.Length == 64)
            .GroupBy(static entry => entry.Key.Root, StringComparer.Ordinal)
            .Select(static group =>
            {
                var stages = group.Select(static entry => entry.Key.Stage).Distinct().Order(StringComparer.Ordinal);

                return (Root: group.Key, Entries: group.Sum(static entry => entry.Value), Stages: string.Join(',', stages));
            })
            .OrderByDescending(static root => root.Entries)
            .ThenBy(static root => root.Root, StringComparer.Ordinal);

        foreach (var root in roots)
        {
            shared.WriteLine($"{root.Root}\t{root.Entries}\t{root.Stages}");
        }
    }

    private static void WritePipelineCombinations(string cache, string output)
    {
        using var writer = new StreamWriter(Path.Combine(output, "pipeline-combinations.tsv"), false);

        writer.WriteLine("capture\tkind\trootSha256\tstateSha256\toutputsSha256\tnativeStageSha256");

        var rows = 0;

        foreach (var capture in EnumerateCaptures(cache))
        {
            var name = Path.GetFileName(capture);
            var kind = name.StartsWith("graphics-", StringComparison.Ordinal) ? "graphics"
                : name.StartsWith("compute-", StringComparison.Ordinal) ? "compute" : "";

            if (kind.Length == 0)
            {
                continue;
            }

            if (++rows > MaximumCaptureRecords)
            {
                throw new InvalidDataException("Pipeline combination row budget exceeded.");
            }

            var stages = string.Join(",", Directory.EnumerateFiles(capture, "*-code.bin", DirectFiles)
                .Order(StringComparer.Ordinal)
                .Select(static path => $"{Path.GetFileName(path)}={HashFile(path)}"));

            writer.WriteLine($"{name}\t{kind}\t{HashFile(Path.Combine(capture, "root.bin"))}\t" +
                             $"{HashFile(Path.Combine(capture, "state.bin"))}\t{HashFile(Path.Combine(capture, "outputs.bin"))}\t{stages}");
        }
    }

    private static void WriteCaptureEvents(string launch, string output)
    {
        using var writer = new StreamWriter(Path.Combine(output, "capture-events.tsv"), false);

        writer.WriteLine("source\tcategory\tevidence");

        var rows = 0;

        void WriteEvent(string source, string category, string detail)
        {
            if (++rows > MaximumEventRows)
            {
                throw new InvalidDataException("Pipeline event row budget exceeded.");
            }

            writer.WriteLine($"{source}\t{category}\t{detail.Replace('\t', ' ')}");
        }

        foreach (var (folder, file) in new[] { ("draw-captures", "draw.txt"), ("compute-captures", "compute.txt") })
        {
            foreach (var capture in EnumerateCaptures(Path.Combine(launch, folder)))
            {
                var path = Path.Combine(capture, file);

                foreach (var line in ReadBoundedLines(path, MaximumManifestBytes))
                {
                    if (line.StartsWith("RTV[", StringComparison.Ordinal)
                        || line.StartsWith("DSV", StringComparison.Ordinal))
                    {
                        WriteEvent(Path.GetFileName(capture), "attachment", line);
                    }
                    else if (line.StartsWith("root table ", StringComparison.Ordinal) ||
                             (line.Contains("descriptor[", StringComparison.Ordinal) &&
                              (line.Contains("resource: format=", StringComparison.Ordinal) ||
                               line.Contains("CBV bytes=", StringComparison.Ordinal))))
                    {
                        WriteEvent(Path.GetFileName(capture), "resource-binding", line);
                    }
                    else if (line.Contains("descriptor[", StringComparison.Ordinal) &&
                             line.Contains("] view:", StringComparison.Ordinal))
                    {
                        WriteEvent(Path.GetFileName(capture), "resource-view", line);
                    }
                    else if (line.StartsWith("[graphics] compute capture ", StringComparison.Ordinal))
                    {
                        WriteEvent(Path.GetFileName(capture), "pipeline-identity", line);
                    }
                }
            }
        }

        foreach (var line in ReadBoundedLines(Path.Combine(launch, "title.log"), MaximumTitleLogBytes))
        {
            var category = ClassifyEvent(line);

            if (category.Length != 0)
            {
                WriteEvent("title.log", category, line);
            }
        }
    }

    private static string ClassifyEvent(string line)
    {
        if (line.StartsWith("[graphics] DGTE SOURCE AUTHORITY:", StringComparison.Ordinal))
        {
            return "texture-authority-refusal";
        }

        if (line.StartsWith("[graphics] DGTE TEXTURE SNAPSHOT:", StringComparison.Ordinal))
        {
            return "texture-authority-snapshot";
        }

        if (line.StartsWith("[graphics] ", StringComparison.Ordinal) &&
            line.Contains(" refused:", StringComparison.OrdinalIgnoreCase))
        {
            return "graphics-operation-refusal";
        }

        if (line.Contains("not executed:", StringComparison.Ordinal) ||
            line.StartsWith("Process terminated.", StringComparison.Ordinal))
        {
            return "runtime-refusal";
        }

        if (line.StartsWith("[graphics] Host DXR", StringComparison.Ordinal))
        {
            return "host-raytracing-capability";
        }

        if (line.StartsWith("[dstorage] Request failed:", StringComparison.Ordinal))
        {
            return "storage-failure";
        }

        if ((line.StartsWith("[loader]", StringComparison.Ordinal)
             || line.StartsWith("[runtime]", StringComparison.Ordinal))
            && line.Contains("missing", StringComparison.OrdinalIgnoreCase))
        {
            return "runtime-dependency";
        }

        return "";
    }

    private static IEnumerable<string> EnumerateCaptures(string directory)
    {
        return Directory.Exists(directory)
            ? Directory.EnumerateDirectories(directory, "*", DirectFiles).Order(StringComparer.Ordinal)
            : [];
    }

    private static IEnumerable<string> ReadBoundedLines(string path, long maximumBytes)
    {
        var file = new FileInfo(path);

        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            return [];
        }

        return file.Length > maximumBytes
            ? throw new InvalidDataException($"Oversized pipeline evidence file: {file.Name}.")
            : File.ReadLines(path);
    }

    private static string HashFile(string path)
    {
        var file = new FileInfo(path);

        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            return "unavailable";
        }

        if (file.Length > MaximumPipelineRecordBytes)
        {
            throw new InvalidDataException($"Oversized captured pipeline record: {file.Name}.");
        }

        using var stream = file.OpenRead();

        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
