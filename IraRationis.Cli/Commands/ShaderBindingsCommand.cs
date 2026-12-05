// SPDX-License-Identifier: GPL-3.0-or-later

using System.Security.Cryptography;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;

namespace IraRationis.Cli.Commands;

internal static class ShaderBindingsCommand
{
    internal static int Execute(string[] args, TextWriter output)
    {
        var computeRoutes = args is ["--compute-routes", _, _];

        if (computeRoutes)
        {
            args = args[1..];
        }

        if (args.Length != 2)
        {
            output.WriteLine("Usage: irx shader-bindings [--compute-routes] <pipeline-inventory-directory> <report-directory>");

            return 2;
        }

        var input = Path.GetFullPath(args[0]);
        var destination = Path.GetFullPath(args[1]);

        if (Directory.Exists(Path.Combine(input, "pipeline-inventory")))
        {
            input = Path.Combine(input, "pipeline-inventory");
        }

        if (!Directory.Exists(input))
        {
            throw new DirectoryNotFoundException(input);
        }

        Directory.CreateDirectory(destination);

        if (computeRoutes)
        {
            return ComputeBindingAudit.Run(input, destination, output);
        }

        using var rows = new StreamWriter(Path.Combine(destination, "bindings.tsv"), false);
        using var errors = new StreamWriter(Path.Combine(destination, "errors.tsv"), false);
        rows.WriteLine(
            "containerSha256\tprogram\tstage\twave\tkind\trootKind\tslot\tuserData\tregister\ttableDword\tshapeOrStride\tdescriptorDwords");
        errors.WriteLine("file\treason");
        var files = 0;
        var programs = 0;
        var resources = 0;
        var refused = 0;

        foreach (var path in Directory.EnumerateFiles(input, "*.cdxil", SearchOption.TopDirectoryOnly))
        {
            if (++files > 100000)
            {
                throw new InvalidDataException("Binding inventory file budget exceeded.");
            }

            try
            {
                if (new FileInfo(path).Length is < 32 or > 64L * 1024 * 1024)
                {
                    throw new InvalidDataException("Container extent refused.");
                }

                var bytes = File.ReadAllBytes(path);
                var hash = Convert.ToHexString(SHA256.HashData(bytes));
                var stages = NativeProgramReader.Read(ShaderContainer.Parse(bytes));

                if (stages.Count == 0)
                {
                    throw new InvalidDataException("No native programs in container.");
                }

                for (var index = 0; index < stages.Count; index++)
                {
                    var program = stages[index];
                    var bindings = NativeBindingMetadata.ReadArchiveResources(program.UsedResources);

                    if (resources > 5_000_000 - bindings.Length)
                    {
                        throw new InvalidOperationException("Binding inventory row budget exceeded.");
                    }

                    programs++;

                    foreach (var binding in bindings)
                    {
                        rows.WriteLine($"{hash}\t{index}\t{program.Stage}\t{(program.Wave64 ? 64 : 32)}\t" +
                                       $"{binding.Kind}\t{binding.RootKind}\t{binding.Slot}\t{binding.UserData}\t{binding.Register}\t"
                                       +
                                       $"{binding.TableDword}\t{binding.ShapeOrStride}\t{binding.DescriptorDwords}");
                    }

                    resources += bindings.Length;
                }
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or NotSupportedException
                                                  or ArgumentException)
            {
                refused++;
                errors.WriteLine(
                    $"{Path.GetFileName(path)}\t{exception.Message.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ')}");
            }
        }

        output.WriteLine(
            $"[shader-bindings] files={files}; programs={programs}; bindings={resources}; refused={refused}; decoded metadata only.");
        var cached = Path.Combine(Path.GetDirectoryName(input) ?? input, "pipeline-cache");

        if (Directory.Exists(cached))
        {
            refused += AuditCachedStages(cached, destination, output);
        }

        return refused == 0 ? 0 : 1;
    }

    private static int AuditCachedStages(string input, string destination, TextWriter output)
    {
        using var rows = new StreamWriter(Path.Combine(destination, "cached-bindings.tsv"), false);
        using var errors = new StreamWriter(Path.Combine(destination, "cached-errors.tsv"), false);
        rows.WriteLine(
            "capture\tstageFile\tcodeSha256\tmetadataSha256\tkind\trootKind\tslot\tuserData\tregister\ttableDword\tshapeOrStride\tdescriptorDwords");
        errors.WriteLine("capture\tstageFile\treason");
        var count = 0;
        var refused = 0;

        foreach (var directory in Directory.EnumerateDirectories(input))
        {
            var capture = Path.GetFileName(directory);

            if (!capture.StartsWith("graphics-", StringComparison.Ordinal)
                && !capture.StartsWith("compute-", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var path in Directory.EnumerateFiles(directory, "*-metadata.bin"))
            {
                if (++count > 32768)
                {
                    throw new InvalidDataException("Cached stage inventory budget exceeded.");
                }

                var name = Path.GetFileName(path);
                var code = Path.Combine(directory, name[..(name.Length - "-metadata.bin".Length)] + "-code.bin");

                try
                {
                    if (new FileInfo(path).Length is < 16 or > 4 * 1024 * 1024 ||
                        new FileInfo(code).Length is < 4 or > 16 * 1024 * 1024)
                    {
                        throw new InvalidDataException("Cached stage extent refused.");
                    }

                    var metadata = File.ReadAllBytes(path);
                    var nativeCode = File.ReadAllBytes(code);
                    var bindings = NativeBindingMetadata.ReadCachedResources(metadata, nativeCode.Length);
                    var codeHash = Convert.ToHexString(SHA256.HashData(nativeCode));
                    var metadataHash = Convert.ToHexString(SHA256.HashData(metadata));

                    foreach (var binding in bindings)
                    {
                        rows.WriteLine($"{capture}\t{name}\t{codeHash}\t{metadataHash}\t" +
                                       $"{binding.Kind}\t{binding.RootKind}\t{binding.Slot}\t{binding.UserData}\t{binding.Register}\t"
                                       +
                                       $"{binding.TableDword}\t{binding.ShapeOrStride}\t{binding.DescriptorDwords}");
                    }
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException
                                                      or NotSupportedException or ArgumentException)
                {
                    refused++;
                    errors.WriteLine(
                        $"{capture}\t{name}\t{exception.Message.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ')}");
                }
            }
        }

        output.WriteLine($"[shader-bindings] cachedStages={count}; decoded={count - refused}; refused={refused}.");

        return refused;
    }
}
