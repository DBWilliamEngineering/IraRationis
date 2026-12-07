// SPDX-License-Identifier: GPL-3.0-or-later

namespace IraRationis.Cli.Commands;

/// <summary>One bounded discovery plan for an archive and its observed runtime containers.</summary>
internal sealed class ShaderCorpusInputPlan
{
    private const int MaximumInputs = 64;

    internal string[] Direct { get; }
    internal string[] Archives { get; }
    internal string[] InventoryRoots { get; }

    private ShaderCorpusInputPlan(string[] direct, string[] archives, string[] inventoryRoots)
    {
        Direct = direct;
        Archives = archives;
        InventoryRoots = inventoryRoots;
    }

    internal static ShaderCorpusInputPlan Discover(
        IReadOnlyList<string> inputs,
        string reportPath,
        int maximumFiles,
        CancellationToken cancellationToken)
    {
        if (inputs.Count is < 1 or > MaximumInputs || maximumFiles < 1)
        {
            throw new ArgumentException(message: "Invalid shader corpus input budget.");
        }

        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var output = Path.GetFullPath(path: reportPath);
        var files = new HashSet<string>(comparer: comparer);
        var roots = new HashSet<string>(comparer: comparer);
        var direct = new List<string>();
        var archives = new List<string>();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        };

        foreach (var input in inputs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.GetFullPath(path: input);
            var attributes = File.GetAttributes(path: path);

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(message: $"Redirected corpus input: {path}");
            }

            if ((attributes & FileAttributes.Directory) == 0)
            {
                Add(path: path, explicitFile: true);
                continue;
            }

            if (!roots.Add(item: path))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(path: path, searchPattern: "*", enumerationOptions: options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                Add(path: file, explicitFile: false);
            }
        }

        if (files.Count == 0)
        {
            throw new InvalidDataException(message: "No supported shader corpus files discovered.");
        }

        direct.Sort(comparer: StringComparer.Ordinal);
        archives.Sort(comparer: StringComparer.Ordinal);
        var inventoryRoots = roots.ToArray();
        Array.Sort(array: inventoryRoots, comparer: StringComparer.Ordinal);
        return new ShaderCorpusInputPlan(direct: direct.ToArray(), archives: archives.ToArray(), inventoryRoots: inventoryRoots);

        void Add(string path, bool explicitFile)
        {
            var extension = Path.GetExtension(path: path).ToLowerInvariant();
            var isDirect = extension is ".cdxil" or ".dxbc" or ".dxil";
            var isArchive = extension is ".sgd" or ".sgd5" || (explicitFile && extension == ".rpf");

            if (!isDirect && !isArchive)
            {
                if (explicitFile)
                {
                    // Preserve the single-file command's format-by-content behavior.
                    isArchive = true;
                }
                else
                {
                    return;
                }
            }

            var canonical = Path.GetFullPath(path: path);
            if (comparer.Equals(x: canonical, y: output))
            {
                throw new ArgumentException(message: "Corpus input and report must be distinct.");
            }

            if (!files.Add(item: canonical))
            {
                return;
            }

            if (files.Count > maximumFiles)
            {
                throw new InvalidDataException(message: "Corpus file count exceeds the shared input budget.");
            }

            if (isDirect)
            {
                direct.Add(item: canonical);
            }
            else
            {
                archives.Add(item: canonical);
            }
        }
    }

    internal int CountWorkItems(Func<string, int> countArchive, int maximumWorkItems, CancellationToken cancellationToken)
    {
        var total = Direct.Length;
        if (total > maximumWorkItems)
        {
            throw new InvalidDataException(message: "Corpus work-item budget exceeded.");
        }

        foreach (var archive in Archives)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = countArchive(arg: archive);
            if (count <= 0 || count > maximumWorkItems - total)
            {
                throw new InvalidDataException(message: "Corpus work-item budget exceeded.");
            }

            total += count;
        }

        return total;
    }

    internal Func<string, int> ReadPriority(TextWriter report, CancellationToken cancellationToken)
    {
        var fanOut = new Dictionary<string, int>(comparer: StringComparer.OrdinalIgnoreCase);
        foreach (var root in InventoryRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = CapturedPipelineDemand.Read(inventory: root, report: report, cancellationToken: cancellationToken);
            source.AccumulateInto(destination: fanOut);
        }

        return identity => fanOut.TryGetValue(key: identity, value: out var count) ? count : 0;
    }
}
