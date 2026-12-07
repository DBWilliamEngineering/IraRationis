using System.Security.Cryptography;
using IraRationis.Graphics.Shaders.Models;

namespace IraRationis.Cli.Commands;

/// <summary>Links captured guest definitions against verified local root/container identities and preparation reports.</summary>
internal static class GuestPipelineLinkCommand
{
    private const long MaximumBlobBytes = 64L * 1024 * 1024;
    private const int MaximumStatusRows = 131072;

    internal static int Execute(string inventory, string preparationReport, TextWriter report)
    {
        inventory = Path.GetFullPath(inventory);
        var directory = Path.Combine(inventory, "guest-pipelines");
        if (!Directory.Exists(directory))
        {
            report.WriteLine("[guest-pipeline-link] No observed guest definitions. Capture title creation calls first.");
            return 3;
        }
        var status = ReadStatuses(preparationReport);
        var verified = new Dictionary<(string Hash, string Extension), bool>();
        var total = 0;
        var linked = 0;
        var prepared = 0;
        var invalid = 0;
        var missing = 0;
        report.WriteLine("identity\tkind\tstages\tstatus");
        foreach (var path in Directory.EnumerateFiles(directory, "*.irxguestpso", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MaxRecursionDepth = 1,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        }))
        {
            if (++total > GuestPipelineDefinition.MaximumDefinitions)
            {
                throw new InvalidDataException("Guest pipeline link inventory exceeds capture bounds.");
            }
            try
            {
                var definition = GuestPipelineDefinition.Decode(GuestPipelineDefinition.ReadVerified(path));
                var root = Verify(definition.Root, ".root.bin");
                var dependencies = root;
                var ready = true;
                foreach (var stage in definition.Stages)
                {
                    dependencies &= Verify(stage.Container, ".cdxil");
                    ready &= status.TryGetValue(stage.Container, out var stageStatus) && stageStatus == "bytecode-ready";
                }
                string state;
                if (!definition.Complete)
                {
                    state = "incomplete-guest-definition";
                    missing++;
                }
                else if (!dependencies)
                {
                    state = "missing-or-corrupt-dependency";
                    missing++;
                }
                else
                {
                    linked++;
                    if (ready)
                    {
                        prepared++;
                        state = "bytecode-dependencies-ready-host-link-not-validated";
                    }
                    else
                    {
                        state = "guest-linked-translation-pending";
                    }
                }
                report.WriteLine($"{Path.GetFileNameWithoutExtension(path)}\t{(definition.Compute ? "compute" : "graphics")}\t{definition.Stages.Length}\t{state}");
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                invalid++;
                report.WriteLine($"{Path.GetFileNameWithoutExtension(path)}\tunknown\t0\tinvalid-definition:{exception.GetType().Name}");
            }
        }
        report.WriteLine($"[guest-pipeline-link] observed={total}; guest-linked={linked}; bytecode-dependencies-ready={prepared}; missing={missing}; invalid={invalid}; native-PSOs=not-measured; title-coverage=unknown");
        return total > 0 && prepared == total && invalid == 0 && missing == 0 ? 0 : 1;

        bool Verify(string identity, string extension)
        {
            var key = (identity, extension);
            if (verified.TryGetValue(key, out var existing))
            {
                return existing;
            }
            var file = Path.Combine(inventory, identity + extension);
            var valid = false;
            if (File.Exists(file))
            {
                var info = new FileInfo(file);
                if (info.Length is > 0 and <= MaximumBlobBytes && (info.Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    using var input = File.OpenRead(file);
                    valid = Convert.ToHexString(SHA256.HashData(input)) == identity;
                }
            }
            verified.Add(key, valid);
            return valid;
        }
    }

    private static Dictionary<string, string> ReadStatuses(string report)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var rows = 0;
        foreach (var line in File.ReadLines(report))
        {
            if (++rows > MaximumStatusRows + 1)
            {
                throw new InvalidDataException("Shader status report exceeds row budget.");
            }
            var fields = line.Split('\t', 3);
            if (fields.Length < 2 || fields[0].Length != 64)
            {
                continue;
            }
            var identity = Convert.ToHexString(Convert.FromHexString(fields[0]));
            if (!result.TryAdd(identity, fields[1]))
            {
                throw new InvalidDataException("Duplicate shader identity in preparation report.");
            }
        }
        return result;
    }
}
