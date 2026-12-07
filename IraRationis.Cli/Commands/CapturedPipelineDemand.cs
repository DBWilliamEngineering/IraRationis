// SPDX-License-Identifier: GPL-3.0-or-later

using IraRationis.Graphics.Shaders.Models;

namespace IraRationis.Cli.Commands;

/// <summary>Read-only scheduling projection of verified captured guest pipeline definitions.</summary>
internal sealed class CapturedPipelineDemand
{
    private const int MaximumStagesPerDefinition = 16;

    private readonly Dictionary<string, int> _fanOut = new(comparer: StringComparer.OrdinalIgnoreCase);

    private CapturedPipelineDemand()
    {
    }

    internal int GetPriority(
        string identity)
    {
        return _fanOut.TryGetValue(
            key: identity,
            value: out var count)
            ? count
            : 0;
    }

    internal void AccumulateInto(Dictionary<string, int> destination)
    {
        foreach (var entry in _fanOut)
        {
            destination.TryGetValue(key: entry.Key, value: out var previous);
            destination[entry.Key] = checked(previous + entry.Value);
        }
    }

    internal static CapturedPipelineDemand Read(
        string inventory,
        TextWriter report,
        CancellationToken cancellationToken)
    {
        var result = new CapturedPipelineDemand();

        var directory = Path.Combine(
            path1: inventory,
            path2: "guest-pipelines");

        if (!Directory.Exists(path: directory))
        {
            return result;
        }

        if ((File.GetAttributes(path: directory) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(message: "Captured pipeline demand directory is a reparse point.");
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MaxRecursionDepth = 1,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        };

        var definitions = 0;
        var complete = 0;
        var rejected = 0;

        var stageSet = new HashSet<string>(
            capacity: MaximumStagesPerDefinition,
            comparer: StringComparer.OrdinalIgnoreCase);

        foreach (var path in Directory.EnumerateFiles(
                     path: directory,
                     searchPattern: "*.irxguestpso",
                     enumerationOptions: options))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (++definitions > GuestPipelineDefinition.MaximumDefinitions)
            {
                throw new InvalidDataException(message: "Captured pipeline demand exceeds definition budget.");
            }

            try
            {
                var definition = GuestPipelineDefinition.Decode(data: GuestPipelineDefinition.ReadVerified(path: path));

                if (!definition.Complete)
                {
                    continue;
                }

                complete++;
                stageSet.Clear();

                foreach (var stage in definition.Stages)
                {
                    if (stageSet.Add(item: stage.Container))
                    {
                        result._fanOut[key: stage.Container]
                            = checked(result.GetPriority(identity: stage.Container) + 1);
                    }
                }
            }
            catch (Exception exception) when (exception is InvalidDataException
                                                  or IOException
                                                  or UnauthorizedAccessException
                                                  or ArgumentException)
            {
                rejected++;
            }
        }

        report.WriteLine(
            value:
            $"[shader-precompile] observed-demand definitions={definitions}; complete-definitions={complete}; rejected={rejected}; distinct-stages={result._fanOut.Count}; native-link=not-measured");

        return result;
    }
}
