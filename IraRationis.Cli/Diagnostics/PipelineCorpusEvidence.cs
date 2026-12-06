// /*
//  * @file PipelineCorpusEvidence.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Diagnostics\PipelineCorpusEvidence.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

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

    internal static void WriteIfAvailable(
        string input,
        string output)
    {
        if (!Directory.Exists(path: input))
        {
            return;
        }

        var directory = Path.TrimEndingDirectorySeparator(path: input);

        var directInventory =
            string.Equals(
                a: Path.GetFileName(path: directory),
                b: InventoryFolder,
                comparisonType: StringComparison.OrdinalIgnoreCase);

        var inventory = directInventory
            ? directory
            : Path.Combine(
                path1: directory,
                path2: InventoryFolder);

        var manifest = Path.Combine(
            path1: inventory,
            path2: InventoryManifest);

        if (!File.Exists(path: manifest))
        {
            return;
        }

        var launch = directInventory
            ? Path.GetDirectoryName(path: directory)
            ?? directory
            : directory;

        WriteRootGroups(
            manifest: manifest,
            output: output);

        WritePipelineCombinations(
            cache: Path.Combine(
                path1: launch,
                path2: "pipeline-cache"),
            output: output);

        WriteCaptureEvents(
            launch: launch,
            output: output);
    }

    private static void WriteRootGroups(
        string manifest,
        string output)
    {
        var groups =
            new Dictionary<(string Stage, string Root, string Capability), int>();

        var rows = 0;

        foreach (var line in ReadBoundedLines(
                         path: manifest,
                         maximumBytes: MaximumManifestBytes)
                     .Skip(count: 1))
        {
            if (++rows > MaximumCaptureRecords)
            {
                throw new InvalidDataException(message: "Pipeline inventory row budget exceeded.");
            }

            var fields = line.Split(separator: '\t');

            if (fields.Length != 6)
            {
                throw new InvalidDataException(message: "Unexpected pipeline inventory column count.");
            }

            var key = (fields[0], fields[2], fields[5]);

            groups[key: key] = groups.GetValueOrDefault(key: key) + 1;
        }

        using var writer = new StreamWriter(
            path: Path.Combine(
                path1: output,
                path2: "root-requirements.tsv"),
            append: false);

        writer.WriteLine(value: "stage\trootSha256\treportedCapability\tshaderEntries");

        foreach ((var key, var count) in groups
                     .OrderByDescending(keySelector: static group => group.Value)
                     .ThenBy(
                         keySelector: static group => group.Key.Stage,
                         comparer: StringComparer.Ordinal)
                     .ThenBy(
                         keySelector: static group => group.Key.Root,
                         comparer: StringComparer.Ordinal)
                     .ThenBy(
                         keySelector: static group => group.Key.Capability,
                         comparer: StringComparer.Ordinal))
        {
            writer.WriteLine(value: $"{key.Stage}\t{key.Root}\t{key.Capability}\t{count}");
        }

        using var shared = new StreamWriter(
            path: Path.Combine(
                path1: output,
                path2: "root-coverage.tsv"),
            append: false);

        shared.WriteLine(value: "rootSha256\tshaderEntries\tstages");

        var roots = groups
            .Where(predicate: static entry => entry.Key.Root.Length == 64)
            .GroupBy(
                keySelector: static entry => entry.Key.Root,
                comparer: StringComparer.Ordinal)
            .Select(
                selector: static group =>
                {
                    var stages = group
                        .Select(selector: static entry => entry.Key.Stage)
                        .Distinct()
                        .Order(comparer: StringComparer.Ordinal);

                    return (Root: group.Key, Entries: group.Sum(selector: static entry => entry.Value),
                        Stages: string.Join(
                            separator: ',',
                            values: stages));
                })
            .OrderByDescending(keySelector: static root => root.Entries)
            .ThenBy(
                keySelector: static root => root.Root,
                comparer: StringComparer.Ordinal);

        foreach (var root in roots)
        {
            shared.WriteLine(value: $"{root.Root}\t{root.Entries}\t{root.Stages}");
        }
    }

    private static void WritePipelineCombinations(
        string cache,
        string output)
    {
        using var writer = new StreamWriter(
            path: Path.Combine(
                path1: output,
                path2: "pipeline-combinations.tsv"),
            append: false);

        writer.WriteLine(value: "capture\tkind\trootSha256\tstateSha256\toutputsSha256\tnativeStageSha256");

        var rows = 0;

        foreach (var capture in EnumerateCaptures(directory: cache))
        {
            var name = Path.GetFileName(path: capture);

            var kind = name.StartsWith(
                value: "graphics-",
                comparisonType: StringComparison.Ordinal)
                ? "graphics"
                : name.StartsWith(
                    value: "compute-",
                    comparisonType: StringComparison.Ordinal)
                    ? "compute"
                    : string.Empty;

            if (kind.Length == 0)
            {
                continue;
            }

            if (++rows > MaximumCaptureRecords)
            {
                throw new InvalidDataException(message: "Pipeline combination row budget exceeded.");
            }

            var stages = string.Join(
                separator: ",",
                values: Directory
                    .EnumerateFiles(
                        path: capture,
                        searchPattern: "*-code.bin",
                        enumerationOptions: DirectFiles)
                    .Order(comparer: StringComparer.Ordinal)
                    .Select(selector: static path => $"{Path.GetFileName(path: path)}={HashFile(path: path)}"));

            writer.WriteLine(
                value: $"{name}\t{kind}\t{HashFile(path: Path.Combine(path1: capture, path2: "root.bin"))}\t"
                + $"{HashFile(path: Path.Combine(path1: capture, path2: "state.bin"))}\t{HashFile(path: Path.Combine(path1: capture, path2: "outputs.bin"))}\t{stages}");
        }
    }

    private static void WriteCaptureEvents(
        string launch,
        string output)
    {
        using var writer = new StreamWriter(
            path: Path.Combine(
                path1: output,
                path2: "capture-events.tsv"),
            append: false);

        writer.WriteLine(value: "source\tcategory\tevidence");

        var rows = 0;

        void WriteEvent(
            string source,
            string category,
            string detail)
        {
            if (++rows > MaximumEventRows)
            {
                throw new InvalidDataException(message: "Pipeline event row budget exceeded.");
            }

            writer.WriteLine(value: $"{source}\t{category}\t{detail.Replace(oldChar: '\t', newChar: ' ')}");
        }

        foreach ((var folder, var file) in new[] { ("draw-captures", "draw.txt"), ("compute-captures", "compute.txt") })
        {
            foreach (var capture in EnumerateCaptures(
                         directory: Path.Combine(
                             path1: launch,
                             path2: folder)))
            {
                var path = Path.Combine(
                    path1: capture,
                    path2: file);

                foreach (var line in ReadBoundedLines(
                             path: path,
                             maximumBytes: MaximumManifestBytes))
                {
                    if (line.StartsWith(
                            value: "RTV[",
                            comparisonType: StringComparison.Ordinal)
                        || line.StartsWith(
                            value: "DSV",
                            comparisonType: StringComparison.Ordinal))
                    {
                        WriteEvent(
                            source: Path.GetFileName(path: capture),
                            category: "attachment",
                            detail: line);
                    }
                    else if (line.StartsWith(
                                 value: "root table ",
                                 comparisonType: StringComparison.Ordinal)
                             || (line.Contains(
                                     value: "descriptor[",
                                     comparisonType: StringComparison.Ordinal)
                                 && (line.Contains(
                                         value: "resource: format=",
                                         comparisonType: StringComparison.Ordinal)
                                     || line.Contains(
                                         value: "CBV bytes=",
                                         comparisonType: StringComparison.Ordinal))))
                    {
                        WriteEvent(
                            source: Path.GetFileName(path: capture),
                            category: "resource-binding",
                            detail: line);
                    }
                    else if (line.Contains(
                                 value: "descriptor[",
                                 comparisonType: StringComparison.Ordinal)
                             && line.Contains(
                                 value: "] view:",
                                 comparisonType: StringComparison.Ordinal))
                    {
                        WriteEvent(
                            source: Path.GetFileName(path: capture),
                            category: "resource-view",
                            detail: line);
                    }
                    else if (line.StartsWith(
                                 value: "[graphics] compute capture ",
                                 comparisonType: StringComparison.Ordinal))
                    {
                        WriteEvent(
                            source: Path.GetFileName(path: capture),
                            category: "pipeline-identity",
                            detail: line);
                    }
                }
            }
        }

        foreach (var line in ReadBoundedLines(
                     path: Path.Combine(
                         path1: launch,
                         path2: "title.log"),
                     maximumBytes: MaximumTitleLogBytes))
        {
            var category = ClassifyEvent(line: line);

            if (category.Length != 0)
            {
                WriteEvent(
                    source: "title.log",
                    category: category,
                    detail: line);
            }
        }
    }

    private static string ClassifyEvent(
        string line)
    {
        if (line.StartsWith(
                value: "[graphics] DGTE SOURCE AUTHORITY:",
                comparisonType: StringComparison.Ordinal))
        {
            return "texture-authority-refusal";
        }

        if (line.StartsWith(
                value: "[graphics] DGTE TEXTURE SNAPSHOT:",
                comparisonType: StringComparison.Ordinal))
        {
            return "texture-authority-snapshot";
        }

        if (line.StartsWith(
                value: "[graphics] ",
                comparisonType: StringComparison.Ordinal)
            && line.Contains(
                value: " refused:",
                comparisonType: StringComparison.OrdinalIgnoreCase))
        {
            return "graphics-operation-refusal";
        }

        if (line.Contains(
                value: "not executed:",
                comparisonType: StringComparison.Ordinal)
            || line.StartsWith(
                value: "Process terminated.",
                comparisonType: StringComparison.Ordinal))
        {
            return "runtime-refusal";
        }

        if (line.StartsWith(
                value: "[graphics] Host DXR",
                comparisonType: StringComparison.Ordinal))
        {
            return "host-raytracing-capability";
        }

        if (line.StartsWith(
                value: "[dstorage] Request failed:",
                comparisonType: StringComparison.Ordinal))
        {
            return "storage-failure";
        }

        if ((line.StartsWith(
                    value: "[loader]",
                    comparisonType: StringComparison.Ordinal)
                || line.StartsWith(
                    value: "[runtime]",
                    comparisonType: StringComparison.Ordinal))
            && line.Contains(
                value: "missing",
                comparisonType: StringComparison.OrdinalIgnoreCase))
        {
            return "runtime-dependency";
        }

        return string.Empty;
    }

    private static IEnumerable<string> EnumerateCaptures(
        string directory)
    {
        return Directory.Exists(path: directory)
            ? Directory
                .EnumerateDirectories(
                    path: directory,
                    searchPattern: "*",
                    enumerationOptions: DirectFiles)
                .Order(comparer: StringComparer.Ordinal)
            : [];
    }

    private static IEnumerable<string> ReadBoundedLines(
        string path,
        long maximumBytes)
    {
        var file = new FileInfo(fileName: path);

        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            return [];
        }

        return file.Length > maximumBytes
            ? throw new InvalidDataException(message: $"Oversized pipeline evidence file: {file.Name}.")
            : File.ReadLines(path: path);
    }

    private static string HashFile(
        string path)
    {
        var file = new FileInfo(fileName: path);

        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            return "unavailable";
        }

        if (file.Length > MaximumPipelineRecordBytes)
        {
            throw new InvalidDataException(message: $"Oversized captured pipeline record: {file.Name}.");
        }

        using var stream = file.OpenRead();

        return Convert.ToHexString(inArray: SHA256.HashData(source: stream));
    }
}
